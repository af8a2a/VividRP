#ifndef VIVIDRP_VIRTUAL_SHADOW_MAP_UNITY_PAGE_CASTER_INCLUDED
#define VIVIDRP_VIRTUAL_SHADOW_MAP_UNITY_PAGE_CASTER_INCLUDED

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Shadow/VirtualShadowMap/VividVirtualShadowMapCaster.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Shadow/VirtualShadowMap/VividVirtualShadowMapProjection.hlsl"

// 112-byte GPU ABI matching C# VSMUnityRigidInstanceData.
struct VSMUnityRigidInstanceData
{
    float4x4 objectToWorld;
    float4 localBoundsCenterAndLayer;
    float4 localBoundsExtentAndBatch;
    float4 worldSphere;
};

StructuredBuffer<VSMUnityRigidInstanceData> _VSMUnityRigidInstances;
StructuredBuffer<uint4> _VSMUnityRigidPageRequests;
StructuredBuffer<uint2> _VSMUnityRigidBatchOffsets;
int _VSMUnityRigidBatchIndex;
// Dedicated global name (never declared in Slab Properties{}) so Slab materials retain
// SRP Batcher compatibility and never shadow the global window scale with a Material default.
int _VSMUnityPageWindowScale;

struct VividVSMUnityPageWindow
{
    VSMUnityRigidInstanceData instance;
    VividVSMProjection projection;
    uint originPage;
    uint mipBase;
    uint mipPages;
    uint2 windowExtent;
    uint2 originTexel;
    uint virtualResolution;
};

bool VividVSMTryUnpackUnityPageWindow(uint instanceID, out VividVSMUnityPageWindow win)
{
    win = (VividVSMUnityPageWindow)0;
    uint2 batchRange = _VSMUnityRigidBatchOffsets[(uint)_VSMUnityRigidBatchIndex];
    if (instanceID >= batchRange.y)
        return false;

    uint4 req = _VSMUnityRigidPageRequests[batchRange.x + instanceID];
    uint instanceIdx = req.x;
    uint originPage = req.y;
    uint vsmId = req.z & 0xFFFFu;
    uint mipPages = max((req.z >> 16u) & 0xFFu, 1u);
    uint2 windowExtent = uint2(
        ((req.z >> 24u) & 0xFu) + 1u,
        ((req.z >> 28u) & 0xFu) + 1u);
    uint mipBase = req.w;

    uint pageSize = (uint)max(_VSMPrototypePageSize, 1);
    uint pageInMip = originPage - mipBase;

    win.instance = _VSMUnityRigidInstances[instanceIdx];
    win.projection = _VSMProjections[vsmId];
    win.originPage = originPage;
    win.mipBase = mipBase;
    win.mipPages = mipPages;
    win.windowExtent = windowExtent;
    win.originTexel = uint2(pageInMip % mipPages, pageInMip / mipPages) * pageSize;
    win.virtualResolution = mipPages * pageSize;
    return true;
}

float3 VividVSMTransformNormalCofactor(float4x4 objectToWorld, float3 normalOS, out float handednessSign)
{
    float3 c0 = float3(objectToWorld[0][0], objectToWorld[1][0], objectToWorld[2][0]);
    float3 c1 = float3(objectToWorld[0][1], objectToWorld[1][1], objectToWorld[2][1]);
    float3 c2 = float3(objectToWorld[0][2], objectToWorld[1][2], objectToWorld[2][2]);
    float3 cof0 = cross(c1, c2);
    float3 cof1 = cross(c2, c0);
    float3 cof2 = cross(c0, c1);
    float det = dot(c0, cof0);
    handednessSign = det < 0.0 ? -1.0 : 1.0;
    float3 nWS = cof0 * normalOS.x + cof1 * normalOS.y + cof2 * normalOS.z;
    if (det < 0.0)
        nWS = -nWS;
    float lenSq = dot(nWS, nWS);
    return lenSq > 1e-12 ? (nWS * rsqrt(lenSq)) : float3(0.0, 1.0, 0.0);
}

float4 VividVSMProjectToWindowClip(float3 positionWS, const VividVSMUnityPageWindow win, float4 shadowBias)
{
    float4 positionCS = mul(win.projection.worldToClip, float4(positionWS, 1.0));
    if (VividVSMProjectionIsDirectional(win.projection))
    {
    #if UNITY_REVERSED_Z
        float clampedZ = min(positionCS.z, positionCS.w * UNITY_NEAR_CLIP_VALUE);
    #else
        float clampedZ = max(positionCS.z, positionCS.w * UNITY_NEAR_CLIP_VALUE);
    #endif
        positionCS.z = lerp(positionCS.z, clampedZ, round(shadowBias.z) == 1.0 ? 1.0 : 0.0);
    }
    uint pageSize = (uint)max(_VSMPrototypePageSize, 1);
    return VividVSMToRasterClip(
        positionCS,
        win.originTexel,
        win.virtualResolution,
        pageSize * (uint)max(_VSMUnityPageWindowScale, 1));
}

#endif
