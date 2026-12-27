#ifndef VIVIDRP_VSM_LOCAL_PROJECTION_INCLUDED
#define VIVIDRP_VSM_LOCAL_PROJECTION_INCLUDED

// Phase 3: Unified Local Light (Point + Spot) One-Pass Projection & UE 5.7.4 Verbatim Local SMRT.
// Ported from ReferenceVSM/VirtualShadowMapProjectionSpot.ush & VirtualShadowMapSMRTTemplate.ush.
// Output: 4-bit x 32 local lights/pixel + blue-noise dither packed into R32G32B32A32_UInt.

// Unity DX12/DXC defines UNITY_COMPILER_DXC / UNITY_HW_SUPPORTS_WAVE rather than PLATFORM_SUPPORTS_WAVE_INTRINSICS.
#if defined(PLATFORM_SUPPORTS_WAVE_INTRINSICS) || defined(UNITY_COMPILER_DXC) || defined(UNITY_HW_SUPPORTS_WAVE)
#define VIVID_VSM_LOCAL_WAVE_INTRINSICS 1
#endif

RWTexture2D<uint4> _VSMLocalShadowMaskBitsRW;
RWStructuredBuffer<uint> _VSMLocalActiveTilesRW;
StructuredBuffer<uint> _VSMLocalActiveTiles;
RWByteAddressBuffer _VSMLocalResolveDispatchArgsRW;
ByteAddressBuffer _VSMLocalResolveDispatchArgs;
int _VSMLocalCheckAreaTiles;
#define VIVID_VSM_LOCAL_TILE_DISPATCH_STRIDE 256u

// x = rayCount, y = samplesPerRay, z = maxSlopeBiasLocal (dimensionless), w = cotMaxRayAngleFromLight
float4 _VSMLocalSMRTParameters;
// x = extrapolateMaxSlope (dimensionless), y = texelDitherScale, z = adaptiveRayCount, w = useSTBN (1/0)
float4 _VSMLocalSMRTSettings;

#if defined(VIVID_VSM_LOCAL_RECEIVER_DEBUG)
static uint g_VSMLocalDebugRays;
static uint g_VSMLocalDebugSamples;
static uint g_VSMLocalDebugDualFace;
#endif

struct VSMLocalSampleResult
{
    bool bValid;
    float Depth;
    uint MipLevel;
    float MipLevelDim;
    float2 VirtualTexelAddressFloat;
    uint2 VirtualTexelAddress;
    uint2 PhysicalTexelAddress;
};

VSMLocalSampleResult SampleVirtualShadowMapLocalFromProjection(VividVSMProjection proj, float2 shadowUV, uint requestedMipLevel)
{
    VSMLocalSampleResult result = (VSMLocalSampleResult)0;
    if (any(shadowUV < 0.0) || any(shadowUV >= 1.0))
        return result;

    uint pageSize = (uint)max(_VSMPrototypePageSize, 1);

    if (VividVSMProjectionIsSinglePage(proj))
    {
        uint pageIndex = proj.addressing.x;
        if (pageIndex >= (uint)_VSMPrototypePageTableEntryCount)
            return result;
        uint entry = _VSMPrototypePageTable[pageIndex];
        if ((entry & VIVID_VSM_PAGE_TABLE_VALID) == 0u)
            return result;

        uint2 physPage = VividVSMPageTableAddress(entry);
        float2 vTexelF = shadowUV * (float)pageSize;
        uint2 vTexel = min((uint2)vTexelF, pageSize - 1u);
        uint2 pTexel = physPage * pageSize + vTexel;
        uint rawDepth = _VSMPhysicalPagePool.Load(int4(pTexel, VIVID_VSM_FINAL_DEPTH_SLICE, 0));

        result.bValid = true;
        result.Depth = asfloat(rawDepth);
        result.MipLevel = 0u;
        result.MipLevelDim = (float)pageSize;
        result.VirtualTexelAddressFloat = vTexelF;
        result.VirtualTexelAddress = vTexel;
        result.PhysicalTexelAddress = pTexel;
        return result;
    }

    uint maxMip = max(proj.addressing.w, 1u) - 1u;
    uint minMip = min(proj.meta.z, maxMip);
    uint queryMip = clamp(requestedMipLevel, minMip, maxMip);
    uint queryPages = VividVSMMipPagesPerAxis(proj.addressing.z, queryMip);
    uint2 queryPage = min((uint2)(shadowUV * (float)queryPages), queryPages - 1u);
    uint pageIndex = VividVSMCalcProjectionPageIndex(proj, queryMip, queryPage);
    if (pageIndex >= (uint)_VSMPrototypePageTableEntryCount)
        return result;

    uint entry = _VSMPrototypePageTable[pageIndex];
    if ((entry & VIVID_VSM_PAGE_TABLE_VALID) == 0u)
        return result;

    uint lodOffset = VividVSMPageTableLOD(entry);
    uint resolvedMip = min(queryMip + lodOffset, maxMip);
    uint resolvedPages = VividVSMMipPagesPerAxis(proj.addressing.z, resolvedMip);
    uint mipRes = resolvedPages * pageSize;

    uint2 physPage = VividVSMPageTableAddress(entry);
    float2 vTexelF = shadowUV * (float)mipRes;
    uint2 vTexel = min((uint2)vTexelF, mipRes - 1u);
    uint2 localTexel = ((pageSize & (pageSize - 1u)) == 0u) ? (vTexel & (pageSize - 1u)) : (vTexel % pageSize);
    uint2 pTexel = physPage * pageSize + localTexel;
    uint rawDepth = _VSMPhysicalPagePool.Load(int4(pTexel, VIVID_VSM_FINAL_DEPTH_SLICE, 0));

    result.bValid = true;
    result.Depth = asfloat(rawDepth);
    result.MipLevel = resolvedMip;
    result.MipLevelDim = (float)mipRes;
    result.VirtualTexelAddressFloat = vTexelF;
    result.VirtualTexelAddress = vTexel;
    result.PhysicalTexelAddress = pTexel;
    return result;
}

VSMLocalSampleResult SampleVirtualShadowMapLocal(uint vsmId, float2 shadowUV, uint requestedMipLevel)
{
    if (vsmId >= (uint)_VSMProjectionCount)
        return (VSMLocalSampleResult)0;
    return SampleVirtualShadowMapLocalFromProjection(_VSMProjections[vsmId], shadowUV, requestedMipLevel);
}

// UE GetTangentBasis(TangentZ) verbatim from MonteCarlo.ush / CapsuleLight.
float3x3 VSMLocalGetTangentBasis(float3 tangentZ)
{
    const float signVal = tangentZ.z >= 0.0 ? 1.0 : -1.0;
    const float a = -rcp(signVal + tangentZ.z);
    const float b = tangentZ.x * tangentZ.y * a;
    float3 tangentX = float3(1.0 + signVal * a * tangentZ.x * tangentZ.x, signVal * b, -signVal * tangentZ.x);
    float3 tangentY = float3(b, signVal + a * tangentZ.y * tangentZ.y, -tangentZ.y);
    return float3x3(tangentX, tangentY, tangentZ);
}

// Analytic tangent-plane depth slope d(z)/d(u,v) in shadow UV space.
// Mathematically identical to UE ComputeDepthSlopeLocalUV using TranslatedWorldToShadowUVNormalMatrix
// without adding a 64-byte matrix to the 256-byte VividVSMProjection ABI.
float2 ComputeDepthSlopeLocalUVFromShadowUVz(VividVSMProjection proj, float4 c, float3 worldNormal)
{
    if (abs(c.w) <= 1e-8)
        return float2(0.0, 0.0);

    float invW = rcp(c.w);
    float3 uvz = c.xyz * invW;
    float3x3 basis = VSMLocalGetTangentBasis(worldNormal);

    float4 dc1 = mul(proj.worldToShadow, float4(basis[0], 0.0));
    float4 dc2 = mul(proj.worldToShadow, float4(basis[1], 0.0));
    float3 duvz1 = (dc1.xyz - uvz * dc1.w) * invW;
    float3 duvz2 = (dc2.xyz - uvz * dc2.w) * invW;

    float det = duvz1.x * duvz2.y - duvz1.y * duvz2.x;
    if (abs(det) <= 1e-20)
        return float2(0.0, 0.0);

    float invDet = rcp(det);
    return float2(
        (duvz1.z * duvz2.y - duvz1.y * duvz2.z) * invDet,
        (duvz1.x * duvz2.z - duvz1.z * duvz2.x) * invDet);
}

float2 ComputeDepthSlopeLocalUVFromProjection(VividVSMProjection proj, float3 positionWS, float3 worldNormal)
{
    return ComputeDepthSlopeLocalUVFromShadowUVz(proj, mul(proj.worldToShadow, float4(positionWS, 1.0)), worldNormal);
}

float2 ComputeDepthSlopeLocalUV(uint vsmId, float3 positionWS, float3 worldNormal)
{
    return ComputeDepthSlopeLocalUVFromProjection(_VSMProjections[vsmId], positionWS, worldNormal);
}

// Compact precomputed page-table addressing for a single (vsmId, queryMip) pair.
// Eliminates repeated 256B _VSMProjections loads and / 3u mip-offset divisions inside ray/step loops.
struct VSMLocalPageTableCache
{
    uint PageTableMipBase;
    uint PagesPerAxis;
    uint QueryPages;
    uint PackedMips; // [0..7]=queryMip, [8..15]=maxMip, [16]=isSinglePage
};

VSMLocalPageTableCache BuildVSMLocalPageTableCache(VividVSMProjection proj, uint requestedMipLevel)
{
    VSMLocalPageTableCache c;
    bool isSinglePage = VividVSMProjectionIsSinglePage(proj);
    uint maxMip = max(proj.addressing.w, 1u) - 1u;
    uint minMip = min(proj.meta.z, maxMip);
    uint queryMip = isSinglePage ? 0u : clamp(requestedMipLevel, minMip, maxMip);
    uint pagesPerAxis = proj.addressing.z;
    uint queryPages = isSinglePage ? 1u : VividVSMMipPagesPerAxis(pagesPerAxis, queryMip);
    c.PageTableMipBase = isSinglePage
        ? proj.addressing.x
        : (proj.addressing.x + VividVSMMipEntryOffset(pagesPerAxis, queryMip));
    c.PagesPerAxis = pagesPerAxis;
    c.QueryPages = queryPages;
    c.PackedMips = (queryMip & 0xFFu) | ((maxMip & 0xFFu) << 8u) | (isSinglePage ? (1u << 16u) : 0u);
    return c;
}

float QueryVirtualShadowMapLocalMipResCached(VSMLocalPageTableCache cache, float2 shadowUV)
{
    if (any(shadowUV < 0.0) || any(shadowUV >= 1.0))
        return 0.0;

    uint pageSize = (uint)max(_VSMPrototypePageSize, 1);
    if ((cache.PackedMips & (1u << 16u)) != 0u)
    {
        if (cache.PageTableMipBase >= (uint)_VSMPrototypePageTableEntryCount)
            return 0.0;
        uint entry = _VSMPrototypePageTable[cache.PageTableMipBase];
        return (entry & VIVID_VSM_PAGE_TABLE_VALID) != 0u ? (float)pageSize : 0.0;
    }

    uint2 queryPage = min((uint2)(shadowUV * (float)cache.QueryPages), cache.QueryPages - 1u);
    uint pageIndex = cache.PageTableMipBase + queryPage.y * cache.QueryPages + queryPage.x;
    if (pageIndex >= (uint)_VSMPrototypePageTableEntryCount)
        return 0.0;

    uint entry = _VSMPrototypePageTable[pageIndex];
    if ((entry & VIVID_VSM_PAGE_TABLE_VALID) == 0u)
        return 0.0;

    uint queryMip = cache.PackedMips & 0xFFu;
    uint maxMip = (cache.PackedMips >> 8u) & 0xFFu;
    uint lodOffset = VividVSMPageTableLOD(entry);
    uint resolvedMip = min(queryMip + lodOffset, maxMip);
    uint resolvedPages = VividVSMMipPagesPerAxis(cache.PagesPerAxis, resolvedMip);
    return (float)(resolvedPages * pageSize);
}

// UE ComputeOptimalSlopeBiasLocal verbatim (VirtualShadowMapProjectionSpot.ush:29-49),
// querying only the page table without issuing a discarded physical-pool texture load.
float ComputeOptimalSlopeBiasLocalCached(
    VividVSMProjection proj,
    VSMLocalPageTableCache pageCache,
    float3 positionWS,
    float2 depthSlopeUV)
{
    float4 shadowUVz = mul(proj.worldToShadow, float4(positionWS, 1.0));
    if (shadowUVz.w <= 1e-8)
        return 0.0;
    float2 shadowUV = shadowUVz.xy / shadowUVz.w;

    float mipRes = QueryVirtualShadowMapLocalMipResCached(pageCache, shadowUV);
    if (mipRes <= 0.0)
        return 0.0;

    float2 vTexelF = shadowUV * mipRes;
    float2 vTexel = min(floor(vTexelF), mipRes - 1.0);
    float2 texelCenterOffsetUV = (vTexel + 0.5 - vTexelF) / mipRes;
    return 2.0 * max(0.0, dot(depthSlopeUV, texelCenterOffsetUV));
}

float ComputeOptimalSlopeBiasLocal(uint vsmId, float3 positionWS, float2 depthSlopeUV, uint minMipLevel)
{
    VividVSMProjection proj = _VSMProjections[vsmId];
    VSMLocalPageTableCache cache = BuildVSMLocalPageTableCache(proj, minMipLevel);
    return ComputeOptimalSlopeBiasLocalCached(proj, cache, positionWS, depthSlopeUV);
}

// UE ComputeShadowResolutionScale adapted to VividRP metres (0.1 cm -> 0.001 m).
// Includes active local page-pressure bias so depth bias & dither stay matched to the resolved mip.
float ComputeShadowResolutionScaleLocal(VividVSMProjection proj, float viewDepth)
{
    float screenPixelRadiusWorld = _VSMCameraViewParams.y > 0.5
        ? viewDepth * _VSMCameraViewParams.x
        : _VSMCameraViewParams.z;
#if defined(VIVID_VSM_PAGE_PRESSURE)
    float pressureBias = _VSMLocalPagePressureEnabled != 0 ? asfloat(_VSMPagePressure[0].x) : 0.0;
#else
    float pressureBias = 0.0;
#endif
    return max(0.001, screenPixelRadiusWorld * exp2(proj.parameters.z + _VSMCameraViewParams.w + pressureBias));
}

// Static spatial interleaved gradient noise (no temporal frame counter) so mip-boundary
// transitions dissolve smoothly without introducing frame-to-frame shimmer.
float VSMStaticSpatialIGN(uint2 pixelPos)
{
    return frac(52.9829189 * frac(dot((float2)pixelPos, float2(0.06711056, 0.00583715))));
}

// UE VirtualShadowMapGetClampedRayDistanceScaleLocal verbatim (VirtualShadowMapProjectionSpot.ush:278-287).
float VirtualShadowMapGetClampedRayDistanceScaleLocal(float cosTheta)
{
    float sinTheta = sqrt(max(0.0, 1.0 - cosTheta * cosTheta));
    return 0.75 * saturate(1.5 / (cosTheta + _VSMLocalSMRTParameters.w * sinTheta));
}

// UE EvolveSobolSeed verbatim from RandomSequence.ush.
uint VSMLocalEvolveSobolSeed(uint seed)
{
    // PCG / LCG step matching UE's 32-bit Sobol seed evolution for step jitter decorrelation across rays.
    return seed * 1664525u + 1013904223u;
}

float4 VSMLocalGetRandomSample(uint2 pixelPos, uint frameIndex, uint rayIndex, uint maxRayCount)
{
    if (_VSMLocalSMRTSettings.w > 0.5)
        return VSMSMRTRandomSample(pixelPos, frameIndex, rayIndex, maxRayCount);

    uint seed = GetVSMStochasticSeed(pixelPos, frameIndex) ^ (rayIndex * 0x9e3779b9u);
    uint h0 = VSMStochasticHash(seed);
    uint h1 = VSMStochasticHash(h0 + 0x68bc21ebu);
    uint h2 = VSMStochasticHash(h1 + 0x9e3779b9u);
    uint h3 = VSMStochasticHash(h2 + 0x68bc21ebu);
    return float4(h0 >> 8, h1 >> 8, h2 >> 8, h3 >> 8) * (1.0 / 16777216.0);
}

float VSMLocalGetScalarNoise(uint2 pixelPos, uint frameIndex)
{
    if (_VSMLocalSMRTSettings.w > 0.5)
        return _VSMSTBNScalar.Load(int3(VSMSMRTNoiseAddress(pixelPos, frameIndex), 0));

    uint h = GetVSMStochasticSeed(pixelPos, frameIndex);
    return (float)(h >> 8) * (1.0 / 16777216.0);
}

// ============================================================================
// UE VirtualShadowMapProjectionSpot.ush: Single-Face & Dual-Cube-Face SMRT
// ============================================================================

struct VSMLocalSMRTSingleRayState
{
    float3 RayStartUVz;
    float3 RayStepUVz;
    float ExtrapolateSlope;
    VSMLocalPageTableCache PageCache;
};

VSMLocalSMRTSingleRayState VSMLocalSMRTSingleRayInitializeFromProjection(
    VividVSMProjection proj,
    VSMLocalPageTableCache pageCache,
    float3 rayStartWS,
    float3 rayEndWS,
    float extrapolateSlope,
    float depthBias,
    bool bClampUVs)
{
    float4 rayStartUVz = mul(proj.worldToShadow, float4(rayStartWS, 1.0));
    float4 rayEndUVz   = mul(proj.worldToShadow, float4(rayEndWS, 1.0));

    rayStartUVz.xyz /= max(rayStartUVz.w, 1e-8);
    rayEndUVz.xyz   /= max(rayEndUVz.w, 1e-8);
    float3 rayStepUVz = rayEndUVz.xyz - rayStartUVz.xyz;

    // Offsets can move it slightly off the edge of spotlight projection. Clamp to edge.
    // Do NOT clamp for dual-face cubemap rays!
    if (bClampUVs)
    {
        rayStartUVz.xy = saturate(rayStartUVz.xy);
    }
    rayStartUVz.z += depthBias;

    VSMLocalSMRTSingleRayState result;
    result.RayStartUVz = rayStartUVz.xyz;
    result.RayStepUVz = rayStepUVz.xyz;
    result.ExtrapolateSlope = abs(extrapolateSlope * rayStepUVz.z);
    result.PageCache = pageCache;
    return result;
}

VSMLocalSMRTSingleRayState VSMLocalSMRTSingleRayInitialize(
    uint vsmId,
    float3 rayStartWS,
    float3 rayEndWS,
    float extrapolateSlope,
    float depthBias,
    uint mipLevel,
    bool bClampUVs)
{
    VividVSMProjection proj = _VSMProjections[vsmId];
    VSMLocalPageTableCache pageCache = BuildVSMLocalPageTableCache(proj, mipLevel);
    return VSMLocalSMRTSingleRayInitializeFromProjection(
        proj, pageCache, rayStartWS, rayEndWS, extrapolateSlope, depthBias, bClampUVs);
}

// Fast step-loop sampler: zero _VSMProjections loads, zero / 3u divisions, power-of-two bitmask texel wrap.
bool SampleVirtualShadowMapLocalDepthCached(VSMLocalPageTableCache cache, float2 shadowUV, out float outDepth)
{
    outDepth = 0.0;
    if (any(shadowUV < 0.0) || any(shadowUV >= 1.0))
        return false;

    uint pageSize = (uint)max(_VSMPrototypePageSize, 1);
    if ((cache.PackedMips & (1u << 16u)) != 0u)
    {
        if (cache.PageTableMipBase >= (uint)_VSMPrototypePageTableEntryCount)
            return false;
        uint entry = _VSMPrototypePageTable[cache.PageTableMipBase];
        if ((entry & VIVID_VSM_PAGE_TABLE_VALID) == 0u)
            return false;
        uint2 physPage = VividVSMPageTableAddress(entry);
        uint2 vTexel = min((uint2)(shadowUV * (float)pageSize), pageSize - 1u);
        uint2 pTexel = physPage * pageSize + vTexel;
        outDepth = asfloat(_VSMPhysicalPagePool.Load(int4(pTexel, VIVID_VSM_FINAL_DEPTH_SLICE, 0)));
        return true;
    }

    uint2 queryPage = min((uint2)(shadowUV * (float)cache.QueryPages), cache.QueryPages - 1u);
    uint pageIndex = cache.PageTableMipBase + queryPage.y * cache.QueryPages + queryPage.x;
    if (pageIndex >= (uint)_VSMPrototypePageTableEntryCount)
        return false;

    uint entry = _VSMPrototypePageTable[pageIndex];
    if ((entry & VIVID_VSM_PAGE_TABLE_VALID) == 0u)
        return false;

    uint queryMip = cache.PackedMips & 0xFFu;
    uint maxMip = (cache.PackedMips >> 8u) & 0xFFu;
    uint lodOffset = VividVSMPageTableLOD(entry);
    uint resolvedMip = min(queryMip + lodOffset, maxMip);
    uint resolvedPages = VividVSMMipPagesPerAxis(cache.PagesPerAxis, resolvedMip);
    uint mipRes = resolvedPages * pageSize;

    uint2 physPage = VividVSMPageTableAddress(entry);
    uint2 vTexel = min((uint2)(shadowUV * (float)mipRes), mipRes - 1u);
    uint2 localTexel = ((pageSize & (pageSize - 1u)) == 0u) ? (vTexel & (pageSize - 1u)) : (vTexel % pageSize);
    uint2 pTexel = physPage * pageSize + localTexel;
    outDepth = asfloat(_VSMPhysicalPagePool.Load(int4(pTexel, VIVID_VSM_FINAL_DEPTH_SLICE, 0)));
    return true;
}

VSMSMRTSample VSMSMRTFindSample(inout VSMLocalSMRTSingleRayState rayState, float sampleTime)
{
    float3 uvz = rayState.RayStartUVz + rayState.RayStepUVz * sampleTime;

    VSMSMRTSample sample = (VSMSMRTSample)0;
    sample.bValid = false;
    sample.ReferenceDepth = uvz.z;
    sample.ExtrapolateSlope = rayState.ExtrapolateSlope;

    if (all(uvz.xy == saturate(uvz.xy)))
    {
#if defined(VIVID_VSM_LOCAL_RECEIVER_DEBUG)
        g_VSMLocalDebugSamples++;
#endif
        float depth;
        if (SampleVirtualShadowMapLocalDepthCached(rayState.PageCache, uvz.xy, depth))
        {
            sample.bValid = true;
            sample.SampleDepth = depth;
        }
    }

    return sample;
}

// Instantiate VSMSMRTRayCast for VSMLocalSMRTSingleRayState (UE VirtualShadowMapSMRTTemplate.ush).
#define VIVID_SMRT_TEMPLATE_RAY_STRUCT VSMLocalSMRTSingleRayState
#include "../SMRT/VSMSMRTTraceTemplate.hlsl"
#undef VIVID_SMRT_TEMPLATE_RAY_STRUCT

struct VSMLocalSMRTTwoCubeFaceRayState
{
    VSMLocalSMRTSingleRayState Face0;
    VSMLocalSMRTSingleRayState Face1;
    bool bSampleInFace1;
};

VSMLocalSMRTTwoCubeFaceRayState VSMLocalSMRTTwoCubeFaceRayInitialize(
    uint vsmId0,
    uint vsmId1,
    float3 rayStartWS,
    float3 rayEndWS,
    float extrapolateSlope,
    float depthBias,
    uint mipLevel)
{
    VSMLocalSMRTTwoCubeFaceRayState result;
    result.Face0 = VSMLocalSMRTSingleRayInitialize(vsmId0, rayStartWS, rayEndWS, extrapolateSlope, depthBias, mipLevel, false);
    result.Face1 = VSMLocalSMRTSingleRayInitialize(vsmId1, rayStartWS, rayEndWS, extrapolateSlope, depthBias, mipLevel, false);
    result.bSampleInFace1 = true;
    return result;
}

VSMSMRTSample VSMSMRTFindSample(inout VSMLocalSMRTTwoCubeFaceRayState rayState, float sampleTime)
{
    // Traces from END to START, so start in Face1 and switch to Face0 on UV exit.
    VSMSMRTSample sample = (VSMSMRTSample)0;
    if (rayState.bSampleInFace1)
    {
        sample = VSMSMRTFindSample(rayState.Face1, sampleTime);
        if (!sample.bValid)
        {
            sample = VSMSMRTFindSample(rayState.Face0, sampleTime);
            sample.bResetExtrapolation = true;
            rayState.bSampleInFace1 = false;
        }
    }
    else
    {
        sample = VSMSMRTFindSample(rayState.Face0, sampleTime);
    }
    return sample;
}

// Instantiate VSMSMRTRayCast for VSMLocalSMRTTwoCubeFaceRayState (UE VirtualShadowMapSMRTTemplate.ush).
#define VIVID_SMRT_TEMPLATE_RAY_STRUCT VSMLocalSMRTTwoCubeFaceRayState
#include "../SMRT/VSMSMRTTraceTemplate.hlsl"
#undef VIVID_SMRT_TEMPLATE_RAY_STRUCT

VSMSMRTResult VSMShadowRayCastSpotLight(
    uint vsmId,
    float3 rayStartWS,
    float3 rayEndWS,
    float depthBias,
    uint mipLevel,
    int numSteps,
    float stepOffset,
    float extrapolateSlope,
    inout VSMLocalSMRTSingleRayState outRayState)
{
    outRayState = VSMLocalSMRTSingleRayInitialize(vsmId, rayStartWS, rayEndWS, extrapolateSlope, depthBias, mipLevel, true);
    return VSMSMRTRayCast(outRayState, numSteps, stepOffset);
}

VSMSMRTResult VSMShadowRayCastPointLightCached(
    uint baseVsmId,
    uint cachedVsmId,
    VividVSMProjection cachedProj,
    VSMLocalPageTableCache cachedPageCache,
    float3 lightPositionWS,
    float3 rayStartWS,
    float3 rayEndWS,
    float depthBias,
    uint mipLevel,
    int numSteps,
    float stepOffset,
    float extrapolateSlope,
    inout VSMLocalSMRTSingleRayState outRayState)
{
    uint startFaceId = baseVsmId + VividVSMGetCubeFace(rayStartWS - lightPositionWS);
    uint endFaceId   = baseVsmId + VividVSMGetCubeFace(rayEndWS - lightPositionWS);

    VSMSMRTResult result;
#if defined(VIVID_VSM_LOCAL_WAVE_INTRINSICS)
    bool anyCrossFace = WaveActiveAnyTrue(startFaceId != endFaceId);
#else
    bool anyCrossFace = (startFaceId != endFaceId);
#endif
    if (anyCrossFace)
    {
#if defined(VIVID_VSM_LOCAL_RECEIVER_DEBUG)
        g_VSMLocalDebugDualFace++;
#endif
        VSMLocalSMRTTwoCubeFaceRayState rayState = VSMLocalSMRTTwoCubeFaceRayInitialize(
            startFaceId, endFaceId, rayStartWS, rayEndWS, extrapolateSlope, depthBias, mipLevel);
        result = VSMSMRTRayCast(rayState, numSteps, stepOffset);
        if (rayState.bSampleInFace1)
            outRayState = rayState.Face1;
        else
            outRayState = rayState.Face0;
    }
    else
    {
        // Fast path: ray stays on a single cube map face; reuse cached projection/page-table offset when unchanged.
        if (endFaceId == cachedVsmId)
        {
            outRayState = VSMLocalSMRTSingleRayInitializeFromProjection(
                cachedProj, cachedPageCache, rayStartWS, rayEndWS, extrapolateSlope, depthBias, true);
        }
        else
        {
            outRayState = VSMLocalSMRTSingleRayInitialize(endFaceId, rayStartWS, rayEndWS, extrapolateSlope, depthBias, mipLevel, true);
        }
        result = VSMSMRTRayCast(outRayState, numSteps, stepOffset);
    }
    return result;
}

VSMSMRTResult VSMShadowRayCastPointLight(
    uint baseVsmId,
    float3 lightPositionWS,
    float3 rayStartWS,
    float3 rayEndWS,
    float depthBias,
    uint mipLevel,
    int numSteps,
    float stepOffset,
    float extrapolateSlope,
    inout VSMLocalSMRTSingleRayState outRayState)
{
    VividVSMProjection dummyProj = (VividVSMProjection)0;
    VSMLocalPageTableCache dummyCache = (VSMLocalPageTableCache)0;
    return VSMShadowRayCastPointLightCached(
        baseVsmId, 0xFFFFFFFFu, dummyProj, dummyCache, lightPositionWS, rayStartWS, rayEndWS,
        depthBias, mipLevel, numSteps, stepOffset, extrapolateSlope, outRayState);
}

// Hard/coarse local VSM test reusing an already-loaded projection & shadow clip coordinate.
// Uses in-page 2x2 bilinear PCF on Single-Page & very coarse mips (<=256px) to eliminate giant
// texel staircase blocks and soften Full <-> Single-Page transitions; fine mips stay 1-tap O(1).
float SampleLocalLightHardVSMCached(
    VividVSMProjection proj,
    float4 shadowClip,
    float distSq,
    float3 worldNormal,
    float viewDepth,
    uint mipLevel)
{
    if (shadowClip.w <= 1e-8)
        return 1.0;
    float3 shadowUVz = shadowClip.xyz * rcp(shadowClip.w);
    if (any(shadowUVz.xy < 0.0) || any(shadowUVz.xy >= 1.0) || shadowUVz.z <= 0.0 || shadowUVz.z >= 1.0)
        return 1.0;

    VSMLocalSampleResult smSample = SampleVirtualShadowMapLocalFromProjection(proj, shadowUVz.xy, mipLevel);
    if (!smSample.bValid)
        return 1.0;

    float shadowResolutionScale = ComputeShadowResolutionScaleLocal(proj, viewDepth);
    float shadowDepthFunctionScale = abs(proj.projectionScales.w / distSq);
    float maxDepthBias = _VSMLocalSMRTParameters.z * shadowResolutionScale * shadowDepthFunctionScale;

    // Single-Page (128x128) or very coarse fallback mips (<=256px): cheap 2x2 in-page bilinear PCF.
    if (smSample.MipLevelDim <= 256.0 && smSample.MipLevelDim > 0.0)
    {
        float depthBias = 0.0;
        if (maxDepthBias > 0.0)
        {
            float2 depthSlopeUV = ComputeDepthSlopeLocalUVFromShadowUVz(proj, shadowClip, worldNormal);
            float2 texelCenterOffsetUV = (float2(smSample.VirtualTexelAddress) + 0.5 - smSample.VirtualTexelAddressFloat) / smSample.MipLevelDim;
            // Scale slightly for 2x2 PCF neighborhood slope tolerance on coarse texels.
            depthBias = min(maxDepthBias, 2.0 * max(0.0, dot(depthSlopeUV, texelCenterOffsetUV))
                + (abs(depthSlopeUV.x) + abs(depthSlopeUV.y)) / smSample.MipLevelDim);
        }
        uint pageSize = (uint)max(_VSMPrototypePageSize, 1);
        uint2 pageOrigin = (smSample.PhysicalTexelAddress / pageSize) * pageSize;
        float2 localF = (smSample.VirtualTexelAddressFloat - floor(smSample.VirtualTexelAddressFloat / (float)pageSize) * (float)pageSize) - 0.5;
        int2 baseLocal = (int2)floor(localF);
        float2 f = localF - (float2)baseLocal;
        int maxLocal = (int)pageSize - 1;
        uint2 t00 = pageOrigin + (uint2)clamp(baseLocal, 0, maxLocal);
        uint2 t10 = pageOrigin + (uint2)clamp(baseLocal + int2(1, 0), 0, maxLocal);
        uint2 t01 = pageOrigin + (uint2)clamp(baseLocal + int2(0, 1), 0, maxLocal);
        uint2 t11 = pageOrigin + (uint2)clamp(baseLocal + int2(1, 1), 0, maxLocal);
        float receiverZ = shadowUVz.z + depthBias;
        float s00 = asfloat(_VSMPhysicalPagePool.Load(int4(t00, VIVID_VSM_FINAL_DEPTH_SLICE, 0))) > receiverZ ? 0.0 : 1.0;
        float s10 = asfloat(_VSMPhysicalPagePool.Load(int4(t10, VIVID_VSM_FINAL_DEPTH_SLICE, 0))) > receiverZ ? 0.0 : 1.0;
        float s01 = asfloat(_VSMPhysicalPagePool.Load(int4(t01, VIVID_VSM_FINAL_DEPTH_SLICE, 0))) > receiverZ ? 0.0 : 1.0;
        float s11 = asfloat(_VSMPhysicalPagePool.Load(int4(t11, VIVID_VSM_FINAL_DEPTH_SLICE, 0))) > receiverZ ? 0.0 : 1.0;
        return lerp(lerp(s00, s10, f.x), lerp(s01, s11, f.x), f.y);
    }

    // Reverse-Z: larger depth is closer to light. Since depthBias is clamped to [0, maxDepthBias],
    // depths <= shadowUVz.z are unconditionally unshadowed without evaluating tangent-plane slope.
    if (smSample.Depth <= shadowUVz.z)
        return 1.0;

    if (maxDepthBias <= 0.0 || smSample.Depth > shadowUVz.z + maxDepthBias)
        return 0.0;

    float depthBias = 0.0;
    if (smSample.MipLevelDim > 0.0)
    {
        float2 depthSlopeUV = ComputeDepthSlopeLocalUVFromShadowUVz(proj, shadowClip, worldNormal);
        float2 texelCenterOffsetUV = (float2(smSample.VirtualTexelAddress) + 0.5 - smSample.VirtualTexelAddressFloat) / smSample.MipLevelDim;
        depthBias = min(maxDepthBias, 2.0 * max(0.0, dot(depthSlopeUV, texelCenterOffsetUV)));
    }

    return (smSample.Depth > shadowUVz.z + depthBias) ? 0.0 : 1.0;
}

float SampleLocalLightHardVSM(
    uint vsmId,
    float3 positionWS,
    float3 worldNormal,
    float viewDepth,
    uint mipLevel)
{
    if (vsmId >= (uint)_VSMProjectionCount)
        return 1.0;
    VividVSMProjection proj = _VSMProjections[vsmId];
    float4 shadowClip = mul(proj.worldToShadow, float4(positionWS, 1.0));
    float3 toLight = proj.selectionSphere.xyz - positionWS;
    float distSq = max(dot(toLight, toLight), 1e-8);
    return SampleLocalLightHardVSMCached(proj, shadowClip, distSq, worldNormal, viewDepth, mipLevel);
}

// UE TraceLocalLight verbatim (VirtualShadowMapProjectionSpot.ush:289-489).
float TraceLocalLightVSM(
    uint baseVsmId,
    bool isPointLight,
    bool isSinglePage,
    float3 lightPositionWS,
    float sourceRadius,
    uint2 pixelPos,
    float viewDepth,
    float3 positionWS,
    float rayStartOffset,
    float noise,
    float3 worldNormal)
{
    const float3 toLight = lightPositionWS - positionWS;
    const float distSq = max(dot(toLight, toLight), 1e-8);
    const float distToLight = sqrt(distSq);
    const float3 coneAxis = toLight / distToLight;
    const float coneSin = saturate(sourceRadius / distToLight);

    uint offsetVsmId = baseVsmId;
    if (isPointLight)
        offsetVsmId += VividVSMGetCubeFace(-toLight);
    if (offsetVsmId >= (uint)_VSMProjectionCount)
        return 1.0;

    VividVSMProjection proj = _VSMProjections[offsetVsmId];
    float4 receiverShadowUVz;
    float fracLod = 0.0;
    uint mipLevel = isSinglePage ? 0u : VividVSMSelectLocalMipLevelWithFrac(proj, positionWS, viewDepth, receiverShadowUVz, fracLod);
    if (isSinglePage)
        receiverShadowUVz = mul(proj.worldToShadow, float4(positionWS, 1.0));
    else if (fracLod >= 0.75)
    {
        uint maxMip = max(proj.addressing.w, 1u) - 1u;
        if (mipLevel < maxMip && VSMStaticSpatialIGN(pixelPos) < saturate((fracLod - 0.75) * 4.0))
            mipLevel++;
    }

    const uint baseMaxRayCount = (uint)clamp((int)_VSMLocalSMRTParameters.x, 1, 16);
    uint samplesPerRay = (uint)clamp((int)_VSMLocalSMRTParameters.y, 0, 16);

    // Smoothly narrow penumbra & dither to zero before the range/view hard-lookup cutoff so
    // transitions are C0-continuous, and keep active SMRT at >= 2 rays to prevent 1-ray flicker.
    const float lightRange = proj.selectionSphere.w;
    const float rangeFade = lightRange > 1e-4
        ? saturate((lightRange - distToLight) / max(lightRange * 0.25, 1e-4))
        : 1.0;
    const float penumbraScale = saturate((coneSin - 0.0015) / 0.0135);
    const float viewFade = saturate((45.0 - viewDepth) / 25.0);
    const float edgeFade = min(rangeFade, viewFade);
    const float softFade = saturate((edgeFade - 0.15) / 0.25);
    const float effectiveConeSin = coneSin * softFade;

    if (isSinglePage || effectiveConeSin <= 0.0015 || samplesPerRay == 0u)
    {
#if defined(VIVID_VSM_LOCAL_RECEIVER_DEBUG)
        g_VSMLocalDebugRays += 1u;
        g_VSMLocalDebugSamples += 1u;
#endif
        return SampleLocalLightHardVSMCached(proj, receiverShadowUVz, distSq, worldNormal, viewDepth, mipLevel);
    }

    const uint minActiveRays = min(baseMaxRayCount, 2u);
    const float rayScale = min(penumbraScale, saturate(edgeFade / 0.6));
    const uint maxRayCount = max(minActiveRays, min(baseMaxRayCount, (uint)ceil((float)baseMaxRayCount * rayScale)));

    const float2 depthSlopeUV = ComputeDepthSlopeLocalUVFromShadowUVz(proj, receiverShadowUVz, worldNormal);
    const VSMLocalPageTableCache pageCache = BuildVSMLocalPageTableCache(proj, mipLevel);
    const float shadowResolutionScale = ComputeShadowResolutionScaleLocal(proj, viewDepth);
    // Rough scaling from world units -> post projection depth (radially symmetric across cube faces).
    const float shadowDepthFunctionScale = abs(proj.projectionScales.w / distSq);

    const float projDitherScale = asfloat(proj.extended.x);
    const float ditherScale = (_VSMLocalSMRTSettings.y * projDitherScale) * shadowResolutionScale * softFade;
    const float maxDitherSlope = _VSMLocalSMRTParameters.z * ditherScale;
    const float maxDepthBias = _VSMLocalSMRTParameters.z * shadowResolutionScale * shadowDepthFunctionScale;

    const float3x3 coneTangentToWorldMatrix = VSMLocalGetTangentBasis(coneAxis);
    const float3 normalPlaneTangent = mul(coneTangentToWorldMatrix, worldNormal);
    const float denomZ = abs(normalPlaneTangent.z) > 1e-6 ? normalPlaneTangent.z : (normalPlaneTangent.z < 0.0 ? -1e-6 : 1e-6);
    const float2 depthSlopeTangent = -normalPlaneTangent.xy / denomZ;

    const uint adaptiveRayCount = (uint)max((int)_VSMLocalSMRTSettings.z, 0);
    uint i = 0u;
    uint rayMissCount = 0u;
    float stepOffset = noise;

    [loop]
    for (; i < maxRayCount; i++)
    {
        float4 randSample = VSMLocalGetRandomSample(pixelPos, (uint)_CSMFrameIndex, i, maxRayCount);

        float2 lightUV = VSMSMRTConcentricDisk(randSample.xy);
        lightUV *= effectiveConeSin;
        float sinTheta2 = dot(lightUV, lightUV);
        float cosTheta = sqrt(max(0.0, 1.0 - sinTheta2));
        float3 dir = mul(float3(lightUV, cosTheta), coneTangentToWorldMatrix);

        float3 rayStartWithDither = positionWS;
        if (ditherScale > 0.0)
        {
            float2 randomOffset = (randSample.zw - 0.5) * ditherScale;
            float offsetZ = min(maxDitherSlope, 2.0 * max(0.0, dot(depthSlopeTangent, randomOffset)));
            float3 offset = mul(float3(randomOffset, offsetZ), coneTangentToWorldMatrix);
            rayStartWithDither += offset;
        }

        float clampedEnd = distToLight * VirtualShadowMapGetClampedRayDistanceScaleLocal(cosTheta);
        float start = min(rayStartOffset, max(clampedEnd - 1e-6, 0.0));

        float3 rayStart = rayStartWithDither + dir * start;
        float3 rayEnd = rayStartWithDither + dir * clampedEnd;

        float depthBias = 0.0;
        if (maxDepthBias > 0.0)
        {
            depthBias = min(maxDepthBias, ComputeOptimalSlopeBiasLocalCached(proj, pageCache, rayStart, depthSlopeUV));
        }

        VSMSMRTResult smrtResult;
        VSMLocalSMRTSingleRayState rayState;
        if (!isPointLight)
        {
            rayState = VSMLocalSMRTSingleRayInitializeFromProjection(
                proj,
                pageCache,
                rayStart,
                rayEnd,
                _VSMLocalSMRTSettings.x,
                depthBias,
                true);
            smrtResult = VSMSMRTRayCast(rayState, (int)samplesPerRay, stepOffset);
        }
        else
        {
            smrtResult = VSMShadowRayCastPointLightCached(
                baseVsmId,
                offsetVsmId,
                proj,
                pageCache,
                lightPositionWS,
                rayStart,
                rayEnd,
                depthBias,
                mipLevel,
                (int)samplesPerRay,
                stepOffset,
                _VSMLocalSMRTSettings.x,
                rayState);
        }

        if (!smrtResult.bValidHit)
            ++rayMissCount;

#if defined(VIVID_VSM_LOCAL_WAVE_INTRINSICS)
        if (maxRayCount > 1u && adaptiveRayCount > 0u)
        {
            if (i == 0u)
            {
                if (WaveActiveAllTrue(!smrtResult.bValidHit))
                    break;
            }
            else if (i >= adaptiveRayCount)
            {
                if (WaveActiveAllTrue(rayMissCount == 0u))
                    break;
            }
        }
#endif

        uint seed = asuint(stepOffset);
        stepOffset = (float)(VSMLocalEvolveSobolSeed(seed) >> 8) * 5.96046447754e-08;
    }

    uint rayCount = min(i + 1u, maxRayCount);
#if defined(VIVID_VSM_LOCAL_RECEIVER_DEBUG)
    g_VSMLocalDebugRays += rayCount;
#endif
    return (float)rayMissCount / (float)rayCount;
}

#if !defined(VIVID_VSM_LOCAL_PUNCTUAL_ONLY)
// ============================================================================
// LTC AreaLight (Rectangle / Tube) Anisotropic SMRT over 6-Face Cubemap VSM
// Ray endpoints sample the BarnDoor-clipped rectangle (or tube segment) while
// tracing seamlessly across cubemap faces via VSMShadowRayCastPointLight.
// ============================================================================
float TraceAreaLightVSM(
    uint baseVsmId,
    bool isSinglePage,
    float3 origCenterWS,
    VSMAreaLightData clippedArea,
    uint2 pixelPos,
    float viewDepth,
    float3 positionWS,
    float rayStartOffset,
    float noise,
    float3 worldNormal)
{
    const float3 toCenter = origCenterWS - positionWS;
    const float distSq = max(dot(toCenter, toCenter), 1e-8);
    const float distToCenter = sqrt(distSq);
    const float3 coneAxis = toCenter / distToCenter;

    uint offsetVsmId = baseVsmId + VividVSMGetCubeFace(-toCenter);
    if (offsetVsmId >= (uint)_VSMProjectionCount)
        return 1.0;

    VividVSMProjection proj = _VSMProjections[offsetVsmId];
    float4 receiverShadowUVz;
    float fracLod = 0.0;
    uint mipLevel = isSinglePage ? 0u : VividVSMSelectLocalMipLevelWithFrac(proj, positionWS, viewDepth, receiverShadowUVz, fracLod);
    if (!isSinglePage && fracLod >= 0.75)
    {
        uint maxMip = max(proj.addressing.w, 1u) - 1u;
        if (mipLevel < maxMip && VSMStaticSpatialIGN(pixelPos) < saturate((fracLod - 0.75) * 4.0))
            mipLevel++;
    }

    const uint baseMaxRayCount = (uint)clamp((int)_VSMLocalSMRTParameters.x, 1, 16);
    uint samplesPerRay = (uint)clamp((int)_VSMLocalSMRTParameters.y, 0, 16);
    bool isRect = clippedArea.lightType == VIVID_VSM_AREA_TYPE_RECTANGLE;
    float maxExtent = isRect ? max(clippedArea.width, clippedArea.height) : clippedArea.width;

    const float lightRange = proj.selectionSphere.w;
    const float rangeFade = lightRange > 1e-4
        ? saturate((lightRange - distToCenter) / max(lightRange * 0.25, 1e-4))
        : 1.0;
    const float softFade = saturate((rangeFade - 0.15) / 0.25);

    if (isSinglePage || maxExtent <= 1e-5 || softFade <= 0.0 || samplesPerRay == 0u)
    {
#if defined(VIVID_VSM_LOCAL_RECEIVER_DEBUG)
        g_VSMLocalDebugRays += 1u;
        g_VSMLocalDebugSamples += 1u;
#endif
        return SampleLocalLightHardVSM(offsetVsmId, positionWS, worldNormal, viewDepth, mipLevel);
    }

    const uint minActiveRays = min(baseMaxRayCount, 2u);
    const uint maxRayCount = max(minActiveRays, min(baseMaxRayCount, (uint)ceil((float)baseMaxRayCount * rangeFade)));

    const float2 depthSlopeUV = ComputeDepthSlopeLocalUVFromShadowUVz(proj, receiverShadowUVz, worldNormal);
    const VSMLocalPageTableCache pageCache = BuildVSMLocalPageTableCache(proj, mipLevel);
    const float shadowResolutionScale = ComputeShadowResolutionScaleLocal(proj, viewDepth);
    const float shadowDepthFunctionScale = abs(proj.projectionScales.w / distSq);

    const float projDitherScale = asfloat(proj.extended.x);
    const float ditherScale = (_VSMLocalSMRTSettings.y * projDitherScale) * shadowResolutionScale * softFade;
    const float maxDitherSlope = _VSMLocalSMRTParameters.z * ditherScale;
    const float maxDepthBias = _VSMLocalSMRTParameters.z * shadowResolutionScale * shadowDepthFunctionScale;

    const float3x3 coneTangentToWorldMatrix = VSMLocalGetTangentBasis(coneAxis);
    const float3 normalPlaneTangent = mul(coneTangentToWorldMatrix, worldNormal);
    const float denomZ = abs(normalPlaneTangent.z) > 1e-6 ? normalPlaneTangent.z : (normalPlaneTangent.z < 0.0 ? -1e-6 : 1e-6);
    const float2 depthSlopeTangent = -normalPlaneTangent.xy / denomZ;

    const uint adaptiveRayCount = (uint)max((int)_VSMLocalSMRTSettings.z, 0);
    uint i = 0u;
    uint rayMissCount = 0u;
    float stepOffset = noise;

    [loop]
    for (; i < maxRayCount; i++)
    {
        float4 randSample = VSMLocalGetRandomSample(pixelPos, (uint)_CSMFrameIndex, i, maxRayCount);

        float3 rayStartWithDither = positionWS;
        if (ditherScale > 0.0)
        {
            float2 randomOffset = (randSample.zw - 0.5) * ditherScale;
            float offsetZ = min(maxDitherSlope, 2.0 * max(0.0, dot(depthSlopeTangent, randomOffset)));
            float3 offset = mul(float3(randomOffset, offsetZ), coneTangentToWorldMatrix);
            rayStartWithDither += offset;
        }

        // Anisotropic sample point on the BarnDoor-clipped rectangle (or tube line segment).
        float3 samplePointWS = clippedArea.positionWS
            + (randSample.x - 0.5) * clippedArea.width * softFade * clippedArea.rightWS;
        if (isRect)
            samplePointWS += (randSample.y - 0.5) * clippedArea.height * softFade * clippedArea.upWS;

        float3 rayVec = samplePointWS - rayStartWithDither;
        float rayLenSq = max(dot(rayVec, rayVec), 1e-8);
        float rayLen = sqrt(rayLenSq);
        float3 dir = rayVec / rayLen;
        float cosTheta = saturate(dot(dir, coneAxis));

        // Clamp ray end to stay strictly inside the emitter plane and avoid cubemap-pole distortion.
        float clampedEnd = rayLen * VirtualShadowMapGetClampedRayDistanceScaleLocal(cosTheta);
        float start = min(rayStartOffset, max(clampedEnd - 1e-6, 0.0));

        float3 rayStart = rayStartWithDither + dir * start;
        float3 rayEnd = rayStartWithDither + dir * clampedEnd;

        float depthBias = 0.0;
        if (maxDepthBias > 0.0)
            depthBias = min(maxDepthBias, ComputeOptimalSlopeBiasLocalCached(proj, pageCache, rayStart, depthSlopeUV));

        VSMLocalSMRTSingleRayState rayState;
        VSMSMRTResult smrtResult = VSMShadowRayCastPointLightCached(
            baseVsmId,
            offsetVsmId,
            proj,
            pageCache,
            origCenterWS,
            rayStart,
            rayEnd,
            depthBias,
            mipLevel,
            (int)samplesPerRay,
            stepOffset,
            _VSMLocalSMRTSettings.x,
            rayState);

        if (!smrtResult.bValidHit)
            ++rayMissCount;

#if defined(VIVID_VSM_LOCAL_WAVE_INTRINSICS)
        if (maxRayCount > 1u && adaptiveRayCount > 0u)
        {
            if (i == 0u)
            {
                if (WaveActiveAllTrue(!smrtResult.bValidHit))
                    break;
            }
            else if (i >= adaptiveRayCount)
            {
                if (WaveActiveAllTrue(rayMissCount == 0u))
                    break;
            }
        }
#endif

        uint seed = asuint(stepOffset);
        stepOffset = (float)(VSMLocalEvolveSobolSeed(seed) >> 8) * 5.96046447754e-08;
    }

    uint rayCount = min(i + 1u, maxRayCount);
#if defined(VIVID_VSM_LOCAL_RECEIVER_DEBUG)
    g_VSMLocalDebugRays += rayCount;
#endif
    return (float)rayMissCount / (float)rayCount;
}
#endif // !defined(VIVID_VSM_LOCAL_PUNCTUAL_ONLY)

// Evaluates all pruned local lights for one scalarized clusterIndex.
// Returns true if the cluster had any pruned local lights (punctual or area) so callers
// can skip 16B/px UAV writes on empty clusters when VIVID_VSM_LOCAL_SKIP_EMPTY_WRITE is enabled.
bool ResolveLocalClusterShadows(
    uint clusterIndex,
    uint2 pixelPos,
    float viewDepth,
    float3 biasedPosWS,
    float3 normalWS,
    VSMReceiverShadingFlags shadingFlags,
    float rayStartOffset,
    float ditherNoise,
    inout uint4 maskBits)
{
    uint packed = _VSMPrunedLightOffsetCount[clusterIndex];
    uint startOffset = packed & LIGHT_CLUSTER_PACKING_OFFSET_MASK;
    uint lightCount = min(
        (packed >> LIGHT_CLUSTER_PACKING_OFFSET_BITS) & LIGHT_CLUSTER_PACKING_COUNT_MASK,
        VIVID_VSM_MAX_PACKED_LOCAL_LIGHTS);

    uint maxPunctualIdx = _VSMUseResidentLightGrid != 0
        ? (uint)max(_VSMResidentLocalLightCapacity, 0)
        : (uint)max(_VSMPunctualLightCount, 0);
    [loop]
    for (uint slot = 0u; slot < lightCount; slot++)
    {
        uint lightIdx = _VSMPrunedLightIndices[startOffset + slot];
#if defined(VIVID_VSM_LOCAL_WAVE_INTRINSICS)
        lightIdx = WaveReadLaneFirst(lightIdx);
#endif
        if (lightIdx >= maxPunctualIdx)
            continue;

        int2 vsmInfo = _VSMPunctualLightVSMInfo[lightIdx];
#if defined(VIVID_VSM_LOCAL_WAVE_INTRINSICS)
        vsmInfo = int2(WaveReadLaneFirst(vsmInfo.x), WaveReadLaneFirst(vsmInfo.y));
#endif
        if (vsmInfo.x < 0)
            continue;

        VSMLocalShadowPunctual light = VSMLoadPunctualLightForShadow(lightIdx);
        bool isPointLight = light.lightType == VIVID_VSM_PUNCTUAL_TYPE_POINT;
        if (!isPointLight && light.lightType != VIVID_VSM_PUNCTUAL_TYPE_SPOT)
            continue;

        float3 toLight = light.positionWS - biasedPosWS;
        float distSq = dot(toLight, toLight);
        if (distSq > light.range * light.range || distSq <= 1e-8)
            continue;

        float invDist = rsqrt(distSq);
        if (!isPointLight)
        {
            float spotCos = dot(-toLight * invDist, light.directionWS);
            if (spotCos * light.angleScale + light.angleOffset <= 0.0)
                continue;
        }

        // Backfacing surfaces relative to the local light disc are fully shadowed (0.0),
        // unless subsurface/thin-walled/hair/dual-normal disables backface culling (UE VirtualShadowMapProjection.usf:187, 224).
        if (!shadingFlags.disableBackfaceCulling
            && VividVSMIsBackfaceToLocalLight(toLight, distSq, invDist, normalWS, light.shapeRadiusSquared))
        {
            VividVSMPackShadowMask4Bit(maskBits, 0.0, slot, ditherNoise);
            continue;
        }

        bool isSinglePage = ((uint)vsmInfo.y & VIVID_VSM_PROJ_FLAG_SINGLE_PAGE) != 0u;
        float sourceRadius = sqrt(max(light.shapeRadiusSquared, 0.0));
        // Decorrelate per-light dither slightly while preserving blue-noise spectrum.
        float lightNoise = frac(ditherNoise + (float)slot * 0.61803398875);
        float3 traceNormalWS = shadingFlags.isHair ? (toLight * invDist) : normalWS;

        float shadowFactor = TraceLocalLightVSM(
            (uint)vsmInfo.x,
            isPointLight,
            isSinglePage,
            light.positionWS,
            sourceRadius,
            pixelPos,
            viewDepth,
            biasedPosWS,
            rayStartOffset,
            lightNoise,
            traceNormalWS);

        VividVSMPackShadowMask4Bit(maskBits, shadowFactor, slot, lightNoise);
    }

    uint areaCount = 0u;
#if !defined(VIVID_VSM_LOCAL_PUNCTUAL_ONLY)
    // Pack LTC AreaLights (Rectangle / Tube) immediately after Punctual slots in the shared uint4 mask.
    uint maxAreaIdx = _VSMUseResidentLightGrid != 0
        ? (uint)max(_VSMResidentLocalLightCapacity, 0)
        : (uint)max(_VSMAreaLightCount, 0);
    if (maxAreaIdx > 0u && lightCount < VIVID_VSM_MAX_PACKED_LOCAL_LIGHTS)
    {
        uint areaPacked = _VSMPrunedLightOffsetCount[(uint)_VSMClusterCount + clusterIndex];
        uint areaStartOffset = areaPacked & LIGHT_CLUSTER_PACKING_OFFSET_MASK;
        areaCount = min(
            (areaPacked >> LIGHT_CLUSTER_PACKING_OFFSET_BITS) & LIGHT_CLUSTER_PACKING_COUNT_MASK,
            VIVID_VSM_MAX_PACKED_LOCAL_LIGHTS - lightCount);

        [loop]
        for (uint a = 0u; a < areaCount; a++)
        {
            uint areaIdx = _VSMPrunedLightIndices[areaStartOffset + a];
            if (areaIdx >= maxAreaIdx)
                continue;

            int4 vsmInfo = _VSMAreaLightVSMInfo[areaIdx];
            if (vsmInfo.x < 0)
                continue;

            float shadowStrength = saturate(asfloat(vsmInfo.z));
            if (shadowStrength <= 0.0)
                continue;

            VSMAreaLightData area = VSMLoadAreaLight(areaIdx);
            bool isRect = area.lightType == VIVID_VSM_AREA_TYPE_RECTANGLE;
            if (!isRect && area.lightType != VIVID_VSM_AREA_TYPE_TUBE)
                continue;

            float3 origCenterWS = area.positionWS;
            float3 fromCenter = biasedPosWS - origCenterWS;
            if (isRect && dot(fromCenter, area.forwardWS) <= 0.0)
                continue;

            float halfExtent = isRect
                ? 0.5 * sqrt(area.width * area.width + area.height * area.height)
                : 0.5 * area.width;
            float effRange = area.range + halfExtent;
            float distSq = dot(fromCenter, fromCenter);
            if (distSq > effRange * effRange || distSq <= 1e-8)
                continue;

            VSMAreaLightData clippedArea = area;
            if (isRect)
            {
                VSMApplyRectangularAreaLightBarnDoor(clippedArea, biasedPosWS);
                if (clippedArea.width <= 1e-4 || clippedArea.height <= 1e-4)
                    continue;
            }

            uint maskSlot = lightCount + a;
            float lightNoise = frac(ditherNoise + (float)maskSlot * 0.61803398875);

            if (!shadingFlags.disableBackfaceCulling
                && VividVSMIsBackfaceToAreaLight(clippedArea, biasedPosWS, normalWS))
            {
                VividVSMPackShadowMask4Bit(maskBits, lerp(1.0, 0.0, shadowStrength), maskSlot, lightNoise);
                continue;
            }

            bool isSinglePage = ((uint)vsmInfo.y & VIVID_VSM_PROJ_FLAG_SINGLE_PAGE) != 0u;
            float3 areaTraceNormalWS = shadingFlags.isHair ? (-fromCenter * rsqrt(distSq)) : normalWS;
            float shadowFactor = TraceAreaLightVSM(
                (uint)vsmInfo.x,
                isSinglePage,
                origCenterWS,
                clippedArea,
                pixelPos,
                viewDepth,
                biasedPosWS,
                rayStartOffset,
                lightNoise,
                areaTraceNormalWS);

            float atten = lerp(1.0, shadowFactor, shadowStrength);
            VividVSMPackShadowMask4Bit(maskBits, atten, maskSlot, lightNoise);
        }
    }
#endif

    return (lightCount + areaCount) > 0u;
}

// ============================================================================
// Phase 3 Kernel: One-Pass Local Light Shadow Projection
// Packs up to 32 local lights/pixel (4-bit + blue-noise dither) into uint4.
// ============================================================================
void ResolveLocalShadowsMain(uint3 id)
{
    uint2 pixelPos = VSMMortonPixel(id.xy);
    if (pixelPos.x >= (uint)_CSMOutputWidth || pixelPos.y >= (uint)_CSMOutputHeight)
        return;

    // Default all 32 4-bit slots to 15 (1.0 = unshadowed).
    uint4 maskBits = uint4(0xFFFFFFFFu, 0xFFFFFFFFu, 0xFFFFFFFFu, 0xFFFFFFFFu);

    float depth = _DepthTexture.Load(int3(pixelPos, 0));
    if (IsSkyPixel(depth) || _VSMProjectionCount <= 0 || _VSMClusterCount <= 0)
    {
#if !defined(VIVID_VSM_LOCAL_SKIP_EMPTY_WRITE)
        _VSMLocalShadowMaskBitsRW[pixelPos] = maskBits;
#endif
        return;
    }

    float3 positionWS = ReconstructWorldPosition(pixelPos, depth);
    bool isForwardOnlyReceiver = false;
    float3 normalWS = LoadVSMReceiverNormalWS(pixelPos, depth, positionWS, isForwardOnlyReceiver);

    float3 positionVS = mul(_VSMCameraViewMatrix, float4(positionWS, 1.0)).xyz;
    float viewDepth = max(-positionVS.z, max(_VSMClusterDepthParams.x, 0.0001));
    uint clusterIndex = VividVSMComputeClusterIndex(pixelPos, viewDepth);
    if (clusterIndex >= (uint)_VSMClusterCount)
    {
#if !defined(VIVID_VSM_LOCAL_SKIP_EMPTY_WRITE)
        _VSMLocalShadowMaskBitsRW[pixelPos] = maskBits;
#endif
        return;
    }

    // Apply UE receiver normal bias once in world space (consistent with directional resolve).
    // Subsurface/thin-walled receivers bypass normal bias and use ScreenRayLength as rayStartOffset.
    VSMReceiverShadingFlags shadingFlags = LoadVSMReceiverShadingFlags(pixelPos);
    if (isForwardOnlyReceiver)
        shadingFlags.disableBackfaceCulling = true;
    float3 biasedPosWS = positionWS;
    float rayStartOffset = 0.0;
    if (_VSMReceiverOffsetParameters.x > 0.0)
    {
        float eyeDepth = dot(_VSMReceiverViewForward, float4(positionWS, 1.0));
        float effectiveDepth = max(eyeDepth, viewDepth);
        if (!shadingFlags.isSubsurface)
        {
            float normalBiasLen = VSMReceiverNormalBiasLength(positionWS - _WorldSpaceCameraPos, effectiveDepth);
            biasedPosWS += normalWS * normalBiasLen;
        }
        if (shadingFlags.isSubsurface || shadingFlags.isHair)
        {
            rayStartOffset = max(effectiveDepth * _VSMReceiverOffsetParameters.y + _VSMReceiverOffsetParameters.z, 0.0);
        }
    }

    float ditherNoise = VSMLocalGetScalarNoise(pixelPos, (uint)_CSMFrameIndex);
    bool hasClusterLights = false;

#if defined(VIVID_VSM_LOCAL_WAVE_INTRINSICS)
    // Wave scalarization over clusterIndex: every active lane inside ResolveLocalClusterShadows
    // reads the exact same pruned light list & projection buffers, and WaveActiveAllTrue early-out
    // operates on the same light even across depth-slice discontinuities.
    for (;;)
    {
        uint scalarCluster = WaveReadLaneFirst(clusterIndex);
        if (clusterIndex == scalarCluster)
        {
            hasClusterLights = ResolveLocalClusterShadows(
                scalarCluster, pixelPos, viewDepth, biasedPosWS, normalWS, shadingFlags, rayStartOffset, ditherNoise, maskBits);
            break;
        }
    }
#else
    hasClusterLights = ResolveLocalClusterShadows(
        clusterIndex, pixelPos, viewDepth, biasedPosWS, normalWS, shadingFlags, rayStartOffset, ditherNoise, maskBits);
#endif

#if defined(VIVID_VSM_LOCAL_SKIP_EMPTY_WRITE)
    if (!hasClusterLights)
        return;
#endif
    _VSMLocalShadowMaskBitsRW[pixelPos] = maskBits;
}

// Tier 3B: Active-tile indirect dispatch builder for local shadow resolve.
// Scans only _VSMPrunedLightOffsetCount per LightGrid tile (e.g. 60x34 tiles at 1080p)
// and emits 8x8 resolve groups only for tiles with at least one shadowed local light.
[numthreads(1, 1, 1)]
void VSMResetLocalResolveArgsCS(uint3 id : SV_DispatchThreadID)
{
    // Layout: [0]=dispatchX (<=256), [1]=dispatchY (<=65535), [2]=dispatchZ (1), [3]=activeTileCount.
    _VSMLocalResolveDispatchArgsRW.Store4(0u, uint4(0u, 1u, 1u, 0u));
}

[numthreads(8, 8, 1)]
void VSMBuildLocalResolveTilesCS(uint3 id : SV_DispatchThreadID)
{
    uint tileSize = max((uint)_VSMClusterParams.x, 1u);
    uint tileCountX = max((uint)_VSMClusterParams.y, 1u);
    uint tileCountY = max((uint)_VSMClusterParams.z, 1u);
    uint sliceCount = max((uint)_VSMClusterParams.w, 1u);
    if (id.x >= tileCountX || id.y >= tileCountY)
        return;

    uint tileBase = id.y * tileCountX + id.x;
    uint tileStride = tileCountX * tileCountY;
    bool hasShadowedLights = false;
    [loop]
    for (uint s = 0u; s < sliceCount; s++)
    {
        uint clusterIdx = s * tileStride + tileBase;
        uint pPacked = _VSMPrunedLightOffsetCount[clusterIdx];
        uint pCount = (pPacked >> LIGHT_CLUSTER_PACKING_OFFSET_BITS) & LIGHT_CLUSTER_PACKING_COUNT_MASK;
        if (pCount > 0u)
        {
            hasShadowedLights = true;
            break;
        }
        if (_VSMLocalCheckAreaTiles != 0)
        {
            uint aPacked = _VSMPrunedLightOffsetCount[(uint)_VSMClusterCount + clusterIdx];
            uint aCount = (aPacked >> LIGHT_CLUSTER_PACKING_OFFSET_BITS) & LIGHT_CLUSTER_PACKING_COUNT_MASK;
            if (aCount > 0u)
            {
                hasShadowedLights = true;
                break;
            }
        }
    }

    uint maxGroupsX = ((uint)_CSMOutputWidth + 7u) >> 3u;
    uint maxGroupsY = ((uint)_CSMOutputHeight + 7u) >> 3u;
    uint gx0 = (id.x * tileSize) >> 3u;
    uint gy0 = (id.y * tileSize) >> 3u;
    uint gx1 = min(((id.x + 1u) * tileSize + 7u) >> 3u, maxGroupsX);
    uint gy1 = min(((id.y + 1u) * tileSize + 7u) >> 3u, maxGroupsY);
    uint emitCount = (hasShadowedLights && gx0 < gx1 && gy0 < gy1) ? ((gx1 - gx0) * (gy1 - gy0)) : 0u;

    uint baseOffset = 0u;
#if defined(VIVID_VSM_LOCAL_WAVE_INTRINSICS)
    uint waveTotal = WaveActiveSum(emitCount);
    if (waveTotal == 0u)
        return;
    uint wavePrefix = WavePrefixSum(emitCount);
    if (WaveIsFirstLane())
    {
        _VSMLocalResolveDispatchArgsRW.InterlockedAdd(12u, waveTotal, baseOffset);
        uint newTotal = baseOffset + waveTotal;
        uint reqX = min(newTotal, VIVID_VSM_LOCAL_TILE_DISPATCH_STRIDE);
        uint reqY = (newTotal + VIVID_VSM_LOCAL_TILE_DISPATCH_STRIDE - 1u) / VIVID_VSM_LOCAL_TILE_DISPATCH_STRIDE;
        uint ignored = 0u;
        _VSMLocalResolveDispatchArgsRW.InterlockedMax(0u, reqX, ignored);
        _VSMLocalResolveDispatchArgsRW.InterlockedMax(4u, reqY, ignored);
    }
    baseOffset = WaveReadLaneFirst(baseOffset) + wavePrefix;
#else
    if (emitCount == 0u)
        return;
    _VSMLocalResolveDispatchArgsRW.InterlockedAdd(12u, emitCount, baseOffset);
    uint newTotal = baseOffset + emitCount;
    uint reqX = min(newTotal, VIVID_VSM_LOCAL_TILE_DISPATCH_STRIDE);
    uint reqY = (newTotal + VIVID_VSM_LOCAL_TILE_DISPATCH_STRIDE - 1u) / VIVID_VSM_LOCAL_TILE_DISPATCH_STRIDE;
    uint ignored = 0u;
    _VSMLocalResolveDispatchArgsRW.InterlockedMax(0u, reqX, ignored);
    _VSMLocalResolveDispatchArgsRW.InterlockedMax(4u, reqY, ignored);
#endif

    if (emitCount == 0u)
        return;

    uint writeIdx = baseOffset;
    [loop]
    for (uint gy = gy0; gy < gy1; gy++)
    {
        [loop]
        for (uint gx = gx0; gx < gx1; gx++)
        {
            _VSMLocalActiveTilesRW[writeIdx++] = (gx & 0xFFFFu) | ((gy & 0xFFFFu) << 16u);
        }
    }
}

void ResolveLocalShadowsIndirect(uint3 groupId, uint3 groupThreadId)
{
    uint tileIdx = groupId.y * VIVID_VSM_LOCAL_TILE_DISPATCH_STRIDE + groupId.x;
    uint activeTileCount = _VSMLocalResolveDispatchArgs.Load(12u);
    if (tileIdx >= activeTileCount)
        return;
    uint packedGroup = _VSMLocalActiveTiles[tileIdx];
    uint2 groupXY = uint2(packedGroup & 0xFFFFu, packedGroup >> 16u);
    uint2 dispatchPixel = groupXY * 8u + groupThreadId.xy;
    ResolveLocalShadowsMain(uint3(dispatchPixel, 0u));
}

[numthreads(8, 8, 1)]
void VSMResolveLocalShadows(uint3 id : SV_DispatchThreadID)
{
    ResolveLocalShadowsMain(id);
}

[numthreads(8, 8, 1)]
void VSMResolveLocalShadowsPunctual(uint3 groupId : SV_GroupID, uint3 groupThreadId : SV_GroupThreadID)
{
    ResolveLocalShadowsIndirect(groupId, groupThreadId);
}

[numthreads(8, 8, 1)]
void VSMResolveLocalShadowsPunctualS2(uint3 groupId : SV_GroupID, uint3 groupThreadId : SV_GroupThreadID)
{
    ResolveLocalShadowsIndirect(groupId, groupThreadId);
}

[numthreads(8, 8, 1)]
void VSMResolveLocalShadowsPunctualS4(uint3 groupId : SV_GroupID, uint3 groupThreadId : SV_GroupThreadID)
{
    ResolveLocalShadowsIndirect(groupId, groupThreadId);
}

[numthreads(8, 8, 1)]
void VSMResolveLocalShadowsAllS4(uint3 groupId : SV_GroupID, uint3 groupThreadId : SV_GroupThreadID)
{
    ResolveLocalShadowsIndirect(groupId, groupThreadId);
}

#if defined(VIVID_VSM_LOCAL_RECEIVER_DEBUG)
#include "../Debug/VSMPageDebug.hlsl"

RWTexture2D<float4> _VSMReceiverDebugOutput;
RWTexture2D<float4> _VSMReceiverDebugData;
Texture2D<uint4> _VSMLocalShadowMaskBits;
int _VSMReceiverDebugMode;
int _VSMDebugLocalLightIndex;

float3 VSMLocalMipColor(uint mip, bool isSinglePage)
{
    if (isSinglePage) return float3(0.95, 0.55, 1.0);
    static const float3 palette[6] =
    {
        float3(1.0, 0.15, 0.1),  // Mip 0 (finest)
        float3(1.0, 0.65, 0.05), // Mip 1
        float3(0.9, 0.95, 0.15), // Mip 2
        float3(0.15, 0.85, 0.3), // Mip 3
        float3(0.1, 0.6, 1.0),   // Mip 4
        float3(0.55, 0.25, 1.0), // Mip 5+ (coarsest)
    };
    return palette[min(mip, 5u)];
}

// Phase 4 Opt-in Local VSM Receiver Debug kernel:
// Mode 11: LocalShadowMask, 12: LocalLightCount, 13: LocalSelectedMip,
// Mode 14: LocalCacheState, 15: LocalSMRTWork.
[numthreads(8, 8, 1)]
void VSMLocalReceiverDebug(uint3 id : SV_DispatchThreadID)
{
    uint2 pixelPos = VSMMortonPixel(id.xy);
    if (pixelPos.x >= (uint)_CSMOutputWidth || pixelPos.y >= (uint)_CSMOutputHeight)
        return;

    float depth = _DepthTexture.Load(int3(pixelPos, 0));
    if (IsSkyPixel(depth) || _VSMProjectionCount <= 0 || _VSMClusterCount <= 0)
    {
        _VSMReceiverDebugData[pixelPos] = -2.0;
        _VSMReceiverDebugOutput[pixelPos] = float4(0.0, 0.0, 0.0, 1.0);
        return;
    }

    float3 positionWS = ReconstructWorldPosition(pixelPos, depth);
    bool isForwardOnlyReceiver = false;
    float3 normalWS = LoadVSMReceiverNormalWS(pixelPos, depth, positionWS, isForwardOnlyReceiver);

    float3 positionVS = mul(_VSMCameraViewMatrix, float4(positionWS, 1.0)).xyz;
    float viewDepth = max(-positionVS.z, max(_VSMClusterDepthParams.x, 0.0001));
    uint clusterIndex = VividVSMComputeClusterIndex(pixelPos, viewDepth);
    if (clusterIndex >= (uint)_VSMClusterCount)
    {
        _VSMReceiverDebugData[pixelPos] = -1.0;
        _VSMReceiverDebugOutput[pixelPos] = float4(0.05, 0.05, 0.08, 1.0);
        return;
    }

    VSMReceiverShadingFlags shadingFlags = LoadVSMReceiverShadingFlags(pixelPos);
    if (isForwardOnlyReceiver)
        shadingFlags.disableBackfaceCulling = true;
    float3 biasedPosWS = positionWS;
    float rayStartOffset = 0.0;
    if (_VSMReceiverOffsetParameters.x > 0.0)
    {
        float eyeDepth = dot(_VSMReceiverViewForward, float4(positionWS, 1.0));
        float effectiveDepth = max(eyeDepth, viewDepth);
        if (!shadingFlags.isSubsurface)
        {
            float normalBiasLen = VSMReceiverNormalBiasLength(positionWS - _WorldSpaceCameraPos, effectiveDepth);
            biasedPosWS += normalWS * normalBiasLen;
        }
        if (shadingFlags.isSubsurface || shadingFlags.isHair)
        {
            rayStartOffset = max(effectiveDepth * _VSMReceiverOffsetParameters.y + _VSMReceiverOffsetParameters.z, 0.0);
        }
    }

    uint packed = _VSMPrunedLightOffsetCount[clusterIndex];
    uint startOffset = packed & LIGHT_CLUSTER_PACKING_OFFSET_MASK;
    uint lightCount = (packed >> LIGHT_CLUSTER_PACKING_OFFSET_BITS) & LIGHT_CLUSTER_PACKING_COUNT_MASK;
    uint4 maskBits = _VSMLocalShadowMaskBits.Load(int3(pixelPos, 0));

    uint activeCount = 0u;
    uint fullCount = 0u;
    uint singleCount = 0u;
    int primarySlot = -1;
    uint primaryLightIdx = 0u;
    uint primaryVsmId = 0u;
    uint primaryFace = 0u;
    bool primaryIsSingle = false;
    bool primaryIsPoint = false;
    float combinedShadow = 1.0;

    uint maxPunctualIdx = _VSMUseResidentLightGrid != 0
        ? (uint)max(_VSMResidentLocalLightCapacity, 0)
        : (uint)max(_VSMPunctualLightCount, 0);
    [loop]
    for (uint slot = 0u; slot < lightCount; slot++)
    {
        uint lightIdx = _VSMPrunedLightIndices[startOffset + slot];
        if (lightIdx >= maxPunctualIdx)
            continue;
        int2 vsmInfo = _VSMPunctualLightVSMInfo[lightIdx];
        if (vsmInfo.x < 0)
            continue;

        bool isSingle = ((uint)vsmInfo.y & VIVID_VSM_PROJ_FLAG_SINGLE_PAGE) != 0u;
        if (isSingle) singleCount++;
        else fullCount++;

        VSMPunctualLightData light = VSMLoadPunctualLight(lightIdx);
        bool isPoint = light.lightType == VIVID_VSM_PUNCTUAL_TYPE_POINT;
        if (!isPoint && light.lightType != VIVID_VSM_PUNCTUAL_TYPE_SPOT)
            continue;

        float3 toLight = light.positionWS - biasedPosWS;
        float distSq = dot(toLight, toLight);
        if (distSq > light.range * light.range || distSq <= 1e-8)
            continue;

        float invDist = rsqrt(distSq);
        if (!isPoint)
        {
            float spotCos = dot(-toLight * invDist, light.directionWS);
            if (spotCos * light.angleScale + light.angleOffset <= 0.0)
                continue;
        }

        activeCount++;
        bool matchesFilter = _VSMDebugLocalLightIndex < 0 || (int)lightIdx == _VSMDebugLocalLightIndex;
        if (matchesFilter && slot < VIVID_VSM_MAX_PACKED_LOCAL_LIGHTS)
            combinedShadow = min(combinedShadow, VividVSMUnpackShadowMask4Bit(maskBits, slot));

        if (matchesFilter && primarySlot < 0)
        {
            uint face = isPoint ? VividVSMGetCubeFace(-toLight) : 0u;
            primarySlot = (int)slot;
            primaryLightIdx = lightIdx;
            primaryVsmId = (uint)vsmInfo.x + face;
            primaryFace = face;
            primaryIsSingle = isSingle;
            primaryIsPoint = isPoint;
        }
    }

    float4 data = float4(-1.0, -1.0, -1.0, -1.0);
    float3 color = float3(0.05, 0.05, 0.08);

    if (_VSMReceiverDebugMode == 11)
    {
        data = float4(combinedShadow, (float)primarySlot, (float)activeCount, primarySlot >= 0 ? 1.0 : 0.0);
        color = primarySlot >= 0 ? combinedShadow.xxx : float3(0.05, 0.05, 0.1);
    }
    else if (_VSMReceiverDebugMode == 12)
    {
        data = float4((float)activeCount, (float)fullCount, (float)singleCount, (float)lightCount);
        float t = saturate((float)activeCount / 12.0);
        color = activeCount == 0u ? float3(0.02, 0.02, 0.03)
            : (t < 0.5 ? lerp(float3(0.1, 0.35, 1.0), float3(0.15, 0.9, 0.25), t * 2.0)
                       : lerp(float3(0.15, 0.9, 0.25), float3(1.0, 0.15, 0.1), (t - 0.5) * 2.0));
    }
    else if (_VSMReceiverDebugMode == 13 && primarySlot >= 0 && primaryVsmId < (uint)_VSMProjectionCount)
    {
        VividVSMProjection proj = _VSMProjections[primaryVsmId];
        float4 shadowUVz;
        uint reqMip = primaryIsSingle ? 0u : VividVSMSelectLocalMipLevel(proj, biasedPosWS, viewDepth, shadowUVz);
        float2 uv = shadowUVz.w > 1e-6 ? shadowUVz.xy / shadowUVz.w : float2(-1.0, -1.0);
        VSMLocalSampleResult sample = SampleVirtualShadowMapLocal(primaryVsmId, uv, reqMip);
        uint resolvedMip = sample.bValid ? sample.MipLevel : reqMip;
        data = float4((float)reqMip, (float)resolvedMip, (float)primaryFace, primaryIsSingle ? 1.0 : 0.0);
        color = sample.bValid ? VSMLocalMipColor(resolvedMip, primaryIsSingle) : float3(1.0, 0.0, 1.0);
    }
    else if (_VSMReceiverDebugMode == 14 && primarySlot >= 0 && primaryVsmId < (uint)_VSMProjectionCount)
    {
        VividVSMProjection proj = _VSMProjections[primaryVsmId];
        float4 shadowUVz = mul(proj.worldToShadow, float4(biasedPosWS, 1.0));
        uint reqMip = primaryIsSingle ? 0u : VividVSMSelectLocalMipLevel(proj, biasedPosWS, viewDepth, shadowUVz);
        if (shadowUVz.w > 1e-6)
        {
            float2 uv = shadowUVz.xy / shadowUVz.w;
            if (all(uv >= 0.0) && all(uv < 1.0))
            {
                uint mipPages = primaryIsSingle ? 1u : VividVSMMipPagesPerAxis(max(proj.addressing.z, 1u), reqMip);
                uint2 page = min((uint2)(uv * (float)mipPages), mipPages - 1u);
                uint pageIdx = VividVSMCalcProjectionPageIndex(proj, primaryIsSingle ? 0u : reqMip, page);
                if (pageIdx < (uint)_VSMPrototypePageTableEntryCount)
                {
                    uint4 metadata = _VSMPrototypePageMetadata[pageIdx];
                    bool allocated = metadata.y != 0u && (metadata.x & kVSMPageAllocated) != 0u;
                    data = float4(metadata.x, metadata.w | _VSMPageRequestFlags[pageIdx], allocated ? metadata.y : 0u, (float)primaryVsmId);
                    color = VSMDebugCacheColor(metadata, allocated, 0u);
                }
            }
        }
    }
    else if (_VSMReceiverDebugMode == 15 && primarySlot >= 0)
    {
        g_VSMLocalDebugRays = 0u;
        g_VSMLocalDebugSamples = 0u;
        g_VSMLocalDebugDualFace = 0u;
        float ditherNoise = VSMLocalGetScalarNoise(pixelPos, (uint)_CSMFrameIndex);
        float shadowAcc = 1.0;

        [loop]
        for (uint slot = 0u; slot < min(lightCount, VIVID_VSM_MAX_PACKED_LOCAL_LIGHTS); slot++)
        {
            uint lightIdx = _VSMPrunedLightIndices[startOffset + slot];
            if (lightIdx >= maxPunctualIdx) continue;
            if (_VSMDebugLocalLightIndex >= 0 && (int)lightIdx != _VSMDebugLocalLightIndex) continue;
            int2 vsmInfo = _VSMPunctualLightVSMInfo[lightIdx];
            if (vsmInfo.x < 0) continue;

            VSMPunctualLightData light = VSMLoadPunctualLight(lightIdx);
            bool isPoint = light.lightType == VIVID_VSM_PUNCTUAL_TYPE_POINT;
            if (!isPoint && light.lightType != VIVID_VSM_PUNCTUAL_TYPE_SPOT) continue;

            float3 toLight = light.positionWS - biasedPosWS;
            float distSq = dot(toLight, toLight);
            if (distSq > light.range * light.range || distSq <= 1e-8) continue;
            float invDist = rsqrt(distSq);
            if (!isPoint && (dot(-toLight * invDist, light.directionWS) * light.angleScale + light.angleOffset <= 0.0)) continue;
            if (!shadingFlags.disableBackfaceCulling
                && VividVSMIsBackfaceToLocalLight(toLight, distSq, invDist, normalWS, light.shapeRadiusSquared)) continue;

            bool isSingle = ((uint)vsmInfo.y & VIVID_VSM_PROJ_FLAG_SINGLE_PAGE) != 0u;
            float sourceRadius = sqrt(max(light.shapeRadiusSquared, 0.0));
            float lightNoise = frac(ditherNoise + (float)slot * 0.61803398875);
            float3 traceNormalWS = shadingFlags.isHair ? (toLight * invDist) : normalWS;
            shadowAcc = min(shadowAcc, TraceLocalLightVSM(
                (uint)vsmInfo.x, isPoint, isSingle, light.positionWS, sourceRadius,
                pixelPos, viewDepth, biasedPosWS, rayStartOffset, lightNoise, traceNormalWS));
        }

        float maxRays = max(_VSMLocalSMRTParameters.x, 1.0);
        float maxSamples = max(maxRays * max(_VSMLocalSMRTParameters.y + 1.0, 1.0), 1.0);
        data = float4((float)g_VSMLocalDebugRays, (float)g_VSMLocalDebugSamples, (float)g_VSMLocalDebugDualFace, shadowAcc);
        color = float3(
            saturate((float)g_VSMLocalDebugRays / maxRays),
            saturate((float)g_VSMLocalDebugSamples / maxSamples),
            g_VSMLocalDebugDualFace > 0u ? 1.0 : 0.0);
    }

    _VSMReceiverDebugData[pixelPos] = data;
    _VSMReceiverDebugOutput[pixelPos] = float4(color, 1.0);
}
#endif

#endif
