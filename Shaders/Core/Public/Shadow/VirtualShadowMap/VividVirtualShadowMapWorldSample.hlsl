#ifndef VIVIDRP_VIRTUAL_SHADOW_MAP_WORLD_SAMPLE_INCLUDED
#define VIVIDRP_VIRTUAL_SHADOW_MAP_WORLD_SAMPLE_INCLUDED

// Lightweight world-space directional VSM visibility lookup for non-GBuffer consumers
// (Volumetric Fog froxels, Physically-Based Sky atmospheric scattering LUT, and Strand Hair).
// Walks directional clipmaps from finest containing level to coarsest resident page.

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Shadow/VirtualShadowMap/VividVirtualShadowMapAddressing.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Shadow/VirtualShadowMap/VividVirtualShadowMapProjection.hlsl"

Texture2DArray<uint> _VSMWorldPhysicalPagePool;
StructuredBuffer<uint> _VSMWorldPageTable;
int _VSMWorldSampleEnabled;
int _VSMWorldProjectionCount;
int _VSMWorldPageSize;
int _VSMWorldPagesPerAxis;
int _VSMWorldVirtualResolution;

float VividSampleDirectionalVSMWorldSpace(float3 positionWS, float3 normalWS, float normalBiasScale)
{
    if (_VSMWorldSampleEnabled == 0 || _VSMWorldProjectionCount <= 0 || _VSMWorldVirtualResolution <= 0)
        return 1.0;

    uint pageSize = (uint)max(_VSMWorldPageSize, 1);
    uint pagesPerAxis = (uint)max(_VSMWorldPagesPerAxis, 1);
    uint pagesPerLevel = pagesPerAxis * pagesPerAxis;
    uint resolution = (uint)max(_VSMWorldVirtualResolution, 1);

    [loop]
    for (int level = 0; level < _VSMWorldProjectionCount; level++)
    {
        VividVSMProjection proj = _VSMProjections[level];
        float worldTexelSize = max(proj.parameters.x, 1e-4);
        float3 biasedPos = positionWS + normalWS * (max(normalBiasScale, 0.0) * worldTexelSize);
        float4 p = mul(proj.worldToShadow, float4(biasedPos, 1.0));
        float invW = rcp(max(abs(p.w), 1e-6));
        float3 uvz = p.xyz * invW;
        if (any(uvz.xy < 0.0) || any(uvz.xy >= 1.0) || uvz.z <= 0.0 || uvz.z >= 1.0)
            continue;

        uint2 vTexel = min((uint2)(uvz.xy * (float)resolution), resolution - 1u);
        uint2 vPage = vTexel / pageSize;
        uint pageIdx = (uint)level * pagesPerLevel + vPage.y * pagesPerAxis + vPage.x;
        uint entry = _VSMWorldPageTable[pageIdx];
        if (!VividVSMPageTableIsNative(entry))
            continue;

        uint2 physicalTexel = VividVSMPageTableAddress(entry) * pageSize + (vTexel % pageSize);
        uint storedDepthBits = _VSMWorldPhysicalPagePool.Load(int4(physicalTexel, VIVID_VSM_FINAL_DEPTH_SLICE, 0));
        uint receiverDepthBits = asuint(saturate(uvz.z + (1.0 / 65536.0)));
        return receiverDepthBits >= storedDepthBits ? 1.0 : 0.0;
    }

    return 1.0;
}

#endif
