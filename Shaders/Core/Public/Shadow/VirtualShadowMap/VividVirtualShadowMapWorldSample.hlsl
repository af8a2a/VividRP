#ifndef VIVIDRP_VIRTUAL_SHADOW_MAP_WORLD_SAMPLE_INCLUDED
#define VIVIDRP_VIRTUAL_SHADOW_MAP_WORLD_SAMPLE_INCLUDED

// Lightweight world-space directional VSM visibility lookup for non-GBuffer consumers
// (Volumetric Fog froxels, Physically-Based Sky atmospheric scattering LUT, and Strand Hair).
// Walks directional clipmaps from finest containing level to coarsest resident page.

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Shadow/VirtualShadowMap/VividVirtualShadowMapAddressing.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Shadow/VirtualShadowMap/VividVirtualShadowMapProjection.hlsl"

Texture2DArray<uint> _VSMWorldPhysicalPagePool;
StructuredBuffer<uint> _VSMWorldPageTable;
StructuredBuffer<uint2> _VSMWorldPhysicalReceiverMasks;
int _VSMWorldSampleEnabled;
int _VSMWorldProjectionCount;
int _VSMWorldPageSize;
int _VSMWorldPagesPerAxis;
int _VSMWorldVirtualResolution;
int _VSMWorldPhysicalPagesPerRow;

int VividVSMComputeWorldStartLevel(float3 positionWS, float minWorldTexelSize = 0.0)
{
    int startLevel = 0;
    VividVSMProjection baseProj = _VSMProjections[0];
    float r0 = -baseProj.selectionSphere.w;
    if (r0 > 1e-4)
    {
        float3 rel = positionWS - baseProj.selectionSphere.xyz;
        float3 lDir = baseProj.lightDirectionAndSpot.xyz;
        float lLenSq = dot(lDir, lDir);
        float3 perp = (lLenSq > 1e-6) ? (rel - lDir * (dot(rel, lDir) * rcp(lLenSq))) : rel;
        float perpDist = length(perp);
        float ratio = perpDist * rcp(r0 * 1.42);
        if (ratio > 1.0)
            startLevel = clamp((int)floor(log2(ratio)), 0, _VSMWorldProjectionCount - 1);
    }
    if (minWorldTexelSize > 1e-5)
    {
        float baseTexel = max(baseProj.parameters.x, 1e-5);
        float texelRatio = minWorldTexelSize * rcp(baseTexel);
        if (texelRatio > 1.0)
            startLevel = max(startLevel, clamp((int)floor(log2(texelRatio)), 0, _VSMWorldProjectionCount - 1));
    }
    return startLevel;
}

float VividSampleDirectionalVSMWorldSpaceDetailed(
    float3 positionWS,
    float3 normalWS,
    float normalBiasScale,
    float depthBias,
    float minWorldTexelSize,
    bool allowCoarseStrideOnUncovered,
    out bool outHitFineVsm,
    out bool outAnyMappedPage,
    out int outHitLevel,
    out uint2 outHitVPage,
    out uint2 outHitPhysOrigin,
    out uint2 outHitReceiverMask,
    out bool outHitUseReceiverMask)
{
    outHitFineVsm = false;
    outAnyMappedPage = false;
    outHitLevel = -1;
    outHitVPage = 0u.xx;
    outHitPhysOrigin = 0u.xx;
    outHitReceiverMask = 0u.xx;
    outHitUseReceiverMask = false;
    if (_VSMWorldSampleEnabled == 0 || _VSMWorldProjectionCount <= 0 || _VSMWorldVirtualResolution <= 0)
        return 1.0;

    uint pageSize = (uint)max(_VSMWorldPageSize, 1);
    uint pagesPerAxis = (uint)max(_VSMWorldPagesPerAxis, 1);
    uint pagesPerLevel = pagesPerAxis * pagesPerAxis;
    uint resolution = (uint)max(_VSMWorldVirtualResolution, 1);
    uint physPagesPerRow = (uint)max(_VSMWorldPhysicalPagesPerRow, 0);

    // Conservative analytical starting clipmap level (both geometric sphere containment and PCF texel footprint).
    int startLevel = VividVSMComputeWorldStartLevel(positionWS, minWorldTexelSize);
    int lastLevel = _VSMWorldProjectionCount - 1;

    [loop]
    for (int level = startLevel; level <= lastLevel; level++)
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

        // VSMPropagateMappedClipmaps writes 0 when NO coarser clipmap level has a native mapped page
        // covering this cell, or encodes the exact lodOffset to the nearest mapped coarser clipmap.
        if ((entry & VIVID_VSM_PAGE_TABLE_VALID) == 0u)
            return 1.0;

        if (!VividVSMPageTableIsNative(entry))
        {
            uint lodOffset = VividVSMPageTableLOD(entry);
            level += max((int)lodOffset, 1) - 1;
            continue;
        }

        outAnyMappedPage = true;
        uint2 texelInPage = vTexel % pageSize;
        uint2 physOrigin = VividVSMPageTableAddress(entry) * pageSize;
        uint storedDepthBits = _VSMWorldPhysicalPagePool.Load(int4(physOrigin + texelInPage, VIVID_VSM_FINAL_DEPTH_SLICE, 0));
        bool useReceiverMask = (proj.meta.y & VIVID_VSM_PROJ_FLAG_USE_RECEIVER_MASK) != 0u;
        uint2 receiverMask = 0xFFFFFFFFu.xx;

        // Record the first native mapped level so PCF taps 1..3 over deep water can reuse its projection/page
        // directly (static casters are never receiver-mask culled) without repeating multi-level walks.
        if (outHitLevel < 0)
        {
            outHitLevel = level;
            outHitVPage = vPage;
            outHitPhysOrigin = physOrigin;
            outHitUseReceiverMask = useReceiverMask;
        }

        // Receiver-masked pages skip unrequested 16x16 dynamic-caster cells (leaving depth cleared to 0).
        // When _VSMWorldPhysicalReceiverMasks is bound, test the exact 8x8 cell bitmask:
        //   - Covered cell with storedDepthBits == 0 -> genuinely sunlit (ALL static+dynamic casters rendered), return 1.0 immediately!
        //   - Uncovered cell -> fall through to coarser clipmap level so dynamic vessel shadows never leak false sunlight.
        if (storedDepthBits == 0u && useReceiverMask)
        {
            if (physPagesPerRow > 0u)
            {
                uint slot = VividVSMPageTableSlot(entry, physPagesPerRow);
                receiverMask = _VSMWorldPhysicalReceiverMasks[slot];
                if (!VividVSMReceiverMaskTexel(receiverMask, texelInPage, pageSize))
                {
                    // Static casters are already verified absent on this native page; stride coarser levels by +2
                    // (clamped to always visit lastLevel) to locate any coarse dynamic-caster cell in half the steps.
                    if (allowCoarseStrideOnUncovered && level + 1 < lastLevel)
                        level += 1;
                    continue;
                }
            }
            else
            {
                continue;
            }
        }
        else if (useReceiverMask && physPagesPerRow > 0u)
        {
            uint slot = VividVSMPageTableSlot(entry, physPagesPerRow);
            receiverMask = _VSMWorldPhysicalReceiverMasks[slot];
        }

        outHitFineVsm = (proj.meta.y & VIVID_VSM_PROJ_FLAG_IS_COARSE_CLIP_LEVEL) == 0u;
        outHitLevel = level;
        outHitVPage = vPage;
        outHitPhysOrigin = physOrigin;
        outHitReceiverMask = receiverMask;
        outHitUseReceiverMask = useReceiverMask;
        uint receiverDepthBits = asuint(saturate(uvz.z + depthBias));
        return receiverDepthBits >= storedDepthBits ? 1.0 : 0.0;
    }

    return 1.0;
}

float VividSampleDirectionalVSMWorldSpaceEx(
    float3 positionWS,
    float3 normalWS,
    float normalBiasScale,
    float depthBias,
    out bool outHitFineVsm,
    out bool outAnyMappedPage)
{
    int unusedLevel;
    uint2 unusedVPage, unusedPhysOrigin, unusedReceiverMask;
    bool unusedUseReceiverMask;
    return VividSampleDirectionalVSMWorldSpaceDetailed(
        positionWS,
        normalWS,
        normalBiasScale,
        depthBias,
        0.0,
        false,
        outHitFineVsm,
        outAnyMappedPage,
        unusedLevel,
        unusedVPage,
        unusedPhysOrigin,
        unusedReceiverMask,
        unusedUseReceiverMask);
}

// Single-projection 4-tap rotated Vogel-disk PCF for world-space ocean/water surfaces:
//   - Starts at the clipmap matching the PCF texel footprint (filterRadius * 0.16 -> ~6 texels/radius),
//     resolving the clipmap hierarchy ONCE for Tap 0.
//   - Evaluates Taps 1..3 in the SAME resolved clipmap using orthographic world-XZ derivatives (2 FMAs/tap) and reuses
//     the resolved physical page origin whenever the tap lands inside the same 128x128 page (~98% hit rate).
float VividSampleDirectionalVSMWorldSpacePCF4(
    float3 posWS,
    float3 normalWS,
    float normalBiasScale,
    float depthBias,
    float filterRadius,
    float baseAngle,
    bool allowMultiTap)
{
    if (_VSMWorldSampleEnabled == 0 || _VSMWorldProjectionCount <= 0 || _VSMWorldVirtualResolution <= 0)
        return 1.0;

    float minTexel = filterRadius * 0.16;
    float r0 = sqrt(0.125) * filterRadius;
    float sa0, ca0;
    sincos(baseAngle, sa0, ca0);
    float3 samplePos0 = posWS + float3(ca0 * r0, 0.0, sa0 * r0);

    bool unusedFineVsm;
    bool anyMappedPage;
    int hitLevel;
    uint2 hitVPage;
    uint2 hitPhysOrigin;
    uint2 hitReceiverMask;
    bool hitUseReceiverMask;
    float tap0 = VividSampleDirectionalVSMWorldSpaceDetailed(
        samplePos0,
        normalWS,
        normalBiasScale,
        depthBias,
        minTexel,
        true,
        unusedFineVsm,
        anyMappedPage,
        hitLevel,
        hitVPage,
        hitPhysOrigin,
        hitReceiverMask,
        hitUseReceiverMask);

    if (!allowMultiTap || !anyMappedPage || hitLevel < 0)
        return tap0;

    uint pageSize = (uint)max(_VSMWorldPageSize, 1);
    uint resolution = (uint)max(_VSMWorldVirtualResolution, 1);
    VividVSMProjection proj = _VSMProjections[hitLevel];
    float worldTexelSize = max(proj.parameters.x, 1e-4);
    float3 biasedCenter = posWS + normalWS * (max(normalBiasScale, 0.0) * worldTexelSize);
    float4 pCenter = mul(proj.worldToShadow, float4(biasedCenter, 1.0));
    float invW = rcp(max(abs(pCenter.w), 1e-6));
    float3 uvzCenter = pCenter.xyz * invW;
    float3 dUvzDx = float3(proj.worldToShadow._m00, proj.worldToShadow._m10, proj.worldToShadow._m20) * invW;
    float3 dUvzDz = float3(proj.worldToShadow._m02, proj.worldToShadow._m12, proj.worldToShadow._m22) * invW;

    // Fast single-level 3-tap evaluation: when Tap 0 already resolved on a lit page (receiverMask covered or
    // verified no dynamic shadow on all coarser levels), testing Taps 1..3 in hitLevel's physical page catches
    // 100% of static & covered dynamic shadow edges in 3 L1-cached Loads with zero extra clipmap walks.
    float sumVis = tap0;
    [loop]
    for (int s = 1; s < 4; s++)
    {
        float r = sqrt(((float)s + 0.5) * 0.25) * filterRadius;
        float ang = baseAngle + (float)s * 2.3999632;
        float sa, ca;
        sincos(ang, sa, ca);
        float dx = ca * r;
        float dz = sa * r;
        float3 uvz = uvzCenter + dUvzDx * dx + dUvzDz * dz;

        float tapVis = 1.0;
        if (all(uvz.xy >= 0.0) && all(uvz.xy < 1.0) && uvz.z > 0.0 && uvz.z < 1.0)
        {
            uint2 vTexel = min((uint2)(uvz.xy * (float)resolution), resolution - 1u);
            uint2 vPage = vTexel / pageSize;
            if (all(vPage == hitVPage))
            {
                uint2 texelInPage = vTexel % pageSize;
                uint storedDepthBits = _VSMWorldPhysicalPagePool.Load(int4(hitPhysOrigin + texelInPage, VIVID_VSM_FINAL_DEPTH_SLICE, 0));
                if (storedDepthBits != 0u)
                {
                    uint receiverDepthBits = asuint(saturate(uvz.z + depthBias));
                    tapVis = receiverDepthBits >= storedDepthBits ? 1.0 : 0.0;
                }
            }
            else
            {
                uint pagesPerAxis = (uint)max(_VSMWorldPagesPerAxis, 1);
                uint pageIdx = (uint)hitLevel * (pagesPerAxis * pagesPerAxis) + vPage.y * pagesPerAxis + vPage.x;
                uint entry = _VSMWorldPageTable[pageIdx];
                if (VividVSMPageTableIsNative(entry))
                {
                    uint2 physTexel = VividVSMPageTableAddress(entry) * pageSize + (vTexel % pageSize);
                    uint storedDepthBits = _VSMWorldPhysicalPagePool.Load(int4(physTexel, VIVID_VSM_FINAL_DEPTH_SLICE, 0));
                    if (storedDepthBits != 0u)
                    {
                        uint receiverDepthBits = asuint(saturate(uvz.z + depthBias));
                        tapVis = receiverDepthBits >= storedDepthBits ? 1.0 : 0.0;
                    }
                }
            }
        }
        sumVis += tapVis;
    }
    return sumVis * 0.25;
}

float VividSampleDirectionalVSMWorldSpaceChecked(
    float3 positionWS,
    float3 normalWS,
    float normalBiasScale,
    float depthBias,
    out bool outHitFineVsm)
{
    bool unusedAnyMappedPage;
    return VividSampleDirectionalVSMWorldSpaceEx(
        positionWS,
        normalWS,
        normalBiasScale,
        depthBias,
        outHitFineVsm,
        unusedAnyMappedPage);
}

float VividSampleDirectionalVSMWorldSpace(
    float3 positionWS,
    float3 normalWS,
    float normalBiasScale,
    float depthBias = (1.0 / 65536.0))
{
    bool unusedFineVsm;
    return VividSampleDirectionalVSMWorldSpaceChecked(positionWS, normalWS, normalBiasScale, depthBias, unusedFineVsm);
}

#endif
