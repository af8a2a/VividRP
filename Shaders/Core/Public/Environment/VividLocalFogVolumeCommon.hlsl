#ifndef VIVIDRP_LOCAL_FOG_VOLUME_COMMON_INCLUDED
#define VIVIDRP_LOCAL_FOG_VOLUME_COMMON_INCLUDED

// Verbatim logic port of UE 5.7.4 LocalFogVolumeCommon.ush (SHA256: 2DE190E9DF026AD1).
//
// Deviation Log vs UE 5.7.4:
// - World unit is Unity meters: UniformScale is already in meters (BaseVolumeRadiusMeters = 5.0 m),
//   so analytical transmittance uses exp(-OpticalDepth * UniformScale) directly without * CENTIMETER_TO_METER.
// - Local vertical height axis is Unity +Y (RayStartU.y, RayDirU.y) instead of UE +Z.
// - Unity HLSL column-major float3x3 stores inverse rotation rows; mul(PreTranslatedInvTransform, vec)
//   transforms camera-relative world vectors into unit-sphere local space.
// - StructuredBuffer<VividLocalFogVolumePackedInstance> stores 4 x uint4 (64 B) per instance matching VividLocalFogVolumeGpuInstance,
//   extending UE 5.7.4 Sphere LFV with oriented non-uniform Box shape + soft border fade.

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Environment/VividHeightFogCommon.hlsl"

#define VIVID_LFV_SHAPE_SPHERE 0u
#define VIVID_LFV_SHAPE_BOX    1u

struct VividLocalFogVolumePackedInstance
{
    uint4 d0;
    uint4 d1;
    uint4 d2;
    uint4 d3;
};

struct VividLocalFogVolumeGpuInstanceData
{
    float3x3 PreTranslatedInvTransform;
    float3   TranslatedWorldPos; // Camera-relative world position (meters)
    float    UniformScale;       // Sphere radius or Box bounding radius in meters
    float    UniformScaleInv;

    uint     Shape;              // 0 = Sphere, 1 = Box
    float    BoxEdgeFade;        // Normalized inward face fade [0..1] for Box

    float    RadialFogExtinction;
    float    HeightFogExtinction;
    float    HeightFogFalloff;
    float    HeightFogOffset;

    float3   Emissive;
    float3   Albedo;
    float    PhaseG;
};

struct VividLocalFogData
{
    float IntegratedLuminanceFactor;
    float Coverage;
};

float2 VividUnpackHalf2(uint packed)
{
    return float2(f16tof32(packed & 0xFFFFu), f16tof32(packed >> 16u));
}

// Exact inverse of VividLocalFogVolume.PackR11G11B10F (UE AsFloat111110).
float3 VividUnpackR11G11B10F(uint packed)
{
    uint hx = (packed & 0xFFE00000u) >> 17u;
    uint hy = (packed & 0x001FFC00u) >> 6u;
    uint hz = (packed & 0x000003FFu) << 5u;
    return float3(f16tof32(hx), f16tof32(hy), f16tof32(hz));
}

float4 VividUnpackUNorm8888(uint packed)
{
    return float4(
        (float)( packed        & 0xFFu),
        (float)((packed >>  8u) & 0xFFu),
        (float)((packed >> 16u) & 0xFFu),
        (float)((packed >> 24u) & 0xFFu)) * (1.0f / 255.0f);
}

// Slab ray intersection against the unit cube [-1, +1]^3. Returns float2(-1, -1) on miss.
float2 VividRayIntersectUnitBox(float3 rayOrigin, float3 rayDir)
{
    float3 safeDir = float3(
        abs(rayDir.x) < 1e-6f ? (rayDir.x >= 0.0f ? 1e-6f : -1e-6f) : rayDir.x,
        abs(rayDir.y) < 1e-6f ? (rayDir.y >= 0.0f ? 1e-6f : -1e-6f) : rayDir.y,
        abs(rayDir.z) < 1e-6f ? (rayDir.z >= 0.0f ? 1e-6f : -1e-6f) : rayDir.z);
    float3 invDir = rcp(safeDir);
    float3 t0 = (-1.0f - rayOrigin) * invDir;
    float3 t1 = ( 1.0f - rayOrigin) * invDir;
    float3 tMin3 = min(t0, t1);
    float3 tMax3 = max(t0, t1);
    float tNear = max(max(tMin3.x, tMin3.y), tMin3.z);
    float tFar  = min(min(tMax3.x, tMax3.y), tMax3.z);
    if (tFar < max(tNear, 0.0f))
        return float2(-1.0f, -1.0f);
    return float2(max(tNear, 0.0f), max(tFar, 0.0f));
}

// Smooth inward face fade inside the unit cube [-1, +1]^3 (0 outside, 1 in core).
float VividEvaluateUnitBoxFade(float3 unitSpacePos, float boxEdgeFade)
{
    float3 distToFace = 1.0f - abs(unitSpacePos);
    if (any(distToFace <= 0.0f))
        return 0.0f;
    if (boxEdgeFade <= 1e-4f)
        return 1.0f;
    float3 f = saturate(distToFace * rcp(boxEdgeFade));
    f = f * f * (3.0f - 2.0f * f);
    return f.x * f.y * f.z;
}

VividLocalFogVolumeGpuInstanceData VividGetLocalFogVolumeGpuInstanceData(
    StructuredBuffer<VividLocalFogVolumePackedInstance> lfvInstancesBuffer,
    uint index)
{
    VividLocalFogVolumeGpuInstanceData data;
    VividLocalFogVolumePackedInstance packedInst = lfvInstancesBuffer[index];

    uint4 d0 = packedInst.d0;
    uint4 d1 = packedInst.d1;
    uint4 d2 = packedInst.d2;
    uint4 d3 = packedInst.d3;

    data.TranslatedWorldPos = asfloat(d0.xyz);
    data.UniformScale = max(asfloat(d0.w), 1e-4f);
    data.UniformScaleInv = rcp(data.UniformScale);
    data.Shape = d1.w;
    data.BoxEdgeFade = saturate(asfloat(d3.w));

    float3 xVec;
    float3 yVec;
    xVec.xy = VividUnpackHalf2(d1.x);
    float2 temp = VividUnpackHalf2(d1.y);
    xVec.z = temp.x;
    yVec.x = temp.y;
    yVec.yz = VividUnpackHalf2(d1.z);
    float3 zVec = cross(xVec, yVec);

    float3 invExtents = data.Shape == VIVID_LFV_SHAPE_BOX
        ? max(asfloat(d3.xyz), 1e-5f)
        : data.UniformScaleInv.xxx;

    data.PreTranslatedInvTransform = float3x3(
        xVec * invExtents.x,
        yVec * invExtents.y,
        zVec * invExtents.z);

    float3 extAndFalloff = VividUnpackR11G11B10F(d2.x);
    data.RadialFogExtinction = extAndFalloff.x;
    data.HeightFogExtinction = extAndFalloff.y;
    data.HeightFogFalloff = max(extAndFalloff.z, 1e-4f);

    data.Emissive = d2.y > 0u ? VividUnpackR11G11B10F(d2.y) : 0.0f.xxx;

    float4 albedoPhase = VividUnpackUNorm8888(d2.z);
    data.Albedo = albedoPhase.rgb;
    data.PhaseG = albedoPhase.a;
    data.HeightFogOffset = asfloat(d2.w);

    return data;
}

// Verbatim analytical sphere + exponential height integral from UE 5.7.4 LocalFogVolumeCommon.ush:166-291,
// extended with exact oriented non-uniform unit-box evaluation.
VividLocalFogData VividLocalFogVolumeEvaluateAnalyticalIntegral(
    VividLocalFogVolumeGpuInstanceData fogInstance,
    float3 rayStartU,
    float3 rayDirU,
    float rayLengthU,
    float metersPerUnit)
{
    VividLocalFogData fogData;
    float radialOpticalDepth = 0.0f;
    float heightOpticalDepth = 0.0f;

    if (fogInstance.RadialFogExtinction > 0.0f)
    {
        if (fogInstance.Shape == VIVID_LFV_SHAPE_BOX)
        {
            if (fogInstance.BoxEdgeFade <= 1e-4f)
            {
                radialOpticalDepth = fogInstance.RadialFogExtinction * rayLengthU;
            }
            else
            {
                // 4-point midpoint quadrature matches MaterialSetupCS smoothstep border fade.
                float fadeAccum = 0.0f;
                [unroll]
                for (uint q = 0u; q < 4u; ++q)
                {
                    float tq = ((float)q + 0.5f) * 0.25f * rayLengthU;
                    fadeAccum += VividEvaluateUnitBoxFade(rayStartU + rayDirU * tq, fogInstance.BoxEdgeFade);
                }
                radialOpticalDepth = fogInstance.RadialFogExtinction * (fadeAccum * 0.25f) * rayLengthU;
            }
        }
        else
        {
            float3 volumeCenterToRayO = rayStartU;
            float b = dot(rayDirU, volumeCenterToRayO);
            float c = dot(volumeCenterToRayO, volumeCenterToRayO) - 1.0f;
            float h = b * b - c;

            if (h >= 0.0f)
            {
                h = sqrt(h);
                float length0 = max(-b - h, 0.0f);
                float length1 = min(max(-b + h, 0.0f), rayLengthU);

                const float length0Sqr = length0 * length0;
                const float length1Sqr = length1 * length1;
                float integral0 = -(c * length0 + b * length0Sqr + length0Sqr * length0 / 3.0f);
                float integral1 = -(c * length1 + b * length1Sqr + length1Sqr * length1 / 3.0f);
                radialOpticalDepth = max(0.0f, fogInstance.RadialFogExtinction * (integral1 - integral0) * (3.0f / 4.0f));
            }
        }
    }

    if (fogInstance.HeightFogExtinction > 0.0f)
    {
        // Unity Y-up vertical axis in unit volume space (UE uses .z).
        float startHeight = rayStartU.y - fogInstance.HeightFogOffset;

        const float safeDirThreshold = 0.0001f;
        const float signRayDirUY = rayDirU.y >= 0.0f ? 1.0f : -1.0f;
        const float safeRayDirUY = abs(rayDirU.y) < safeDirThreshold ? safeDirThreshold * signRayDirUY : rayDirU.y;

        float factor0 = max(-80.0f, startHeight * fogInstance.HeightFogFalloff);
        float factor1 = safeRayDirUY * rayLengthU * fogInstance.HeightFogFalloff;

        heightOpticalDepth = (fogInstance.HeightFogExtinction / (fogInstance.HeightFogFalloff * safeRayDirUY))
            * (exp(-factor0) - exp(-(factor0 + factor1)));
        heightOpticalDepth = max(0.0f, heightOpticalDepth);
    }

    // Coverage multiplication for soft edges (UE reference path).
    float tr = exp(-radialOpticalDepth);
    float th = exp(-heightOpticalDepth);
    float tCombined = max(1.0f - (1.0f - tr) * (1.0f - th), 1e-7f);
    float opticalDepth = -log(tCombined);

    // Convert unit-space optical depth to world meters along this ray direction.
    float transmittance = exp(-opticalDepth * metersPerUnit);

    fogData.Coverage = 1.0f - transmittance;
    fogData.IntegratedLuminanceFactor = fogData.Coverage;
    return fogData;
}

// Evaluates analytical LocalFogVolume single scattering + emissive (un-exposed linear radiance).
float3 VividLocalFogVolumeEvaluateInScattering(
    VividLocalFogVolumeGpuInstanceData fogInstance,
    VividLocalFogData fogData,
    float3 rayDirWorld,
    float3 skyLightingLinear,
    float directionalShadow = 1.0f)
{
    float3 inScattering = 0.0f;

    // Directional sun/moon contribution matching VolumetricFog phase sign.
    inScattering += _LfvDirLightColor.rgb * directionalShadow * VividHenyeyGreensteinPhase(-fogInstance.PhaseG, dot(rayDirWorld, _LfvDirLightDir.xyz));

    // SkyLight ambient contribution.
    if (_VolFogSkyLightParams.w > 0.0f)
    {
        inScattering += _VolFogSkyLightParams.w * skyLightingLinear;
    }

    inScattering *= fogInstance.Albedo;
    inScattering += fogInstance.Emissive;

    return inScattering * fogData.IntegratedLuminanceFactor;
}

// Evaluates one LocalFogVolume instance analytically along camera-relative ray (meters).
// Returns float4(UnexposedInscatteringRGB, Transmittance).
float4 VividGetLFVInstanceContribution(
    StructuredBuffer<VividLocalFogVolumePackedInstance> lfvInstancesBuffer,
    uint instanceIndex,
    float3 camRayRelWorldDir,
    float3 depthBufferRelWorldPos,
    float3 skyLightingLinear,
    bool excludeVolumetricFogRange,
    float shadowJitter = 0.5f)
{
    VividLocalFogVolumeGpuInstanceData fogInstance = VividGetLocalFogVolumeGpuInstanceData(lfvInstancesBuffer, instanceIndex);

    float3 luminanceColor = 0.0f;
    float transmittance = 1.0f;

    // Camera origin in camera-relative world space is (0, 0, 0).
    float3 depthBufferPosU = mul(fogInstance.PreTranslatedInvTransform, depthBufferRelWorldPos - fogInstance.TranslatedWorldPos);
    float3 rayPosU = mul(fogInstance.PreTranslatedInvTransform, -fogInstance.TranslatedWorldPos);
    float3 rayDirUUnnorm = mul(fogInstance.PreTranslatedInvTransform, camRayRelWorldDir);
    float invMetersPerUnit = max(length(rayDirUUnnorm), 1e-6f);
    float metersPerUnit = rcp(invMetersPerUnit);
    float3 rayDirU = rayDirUUnnorm * metersPerUnit;

    float2 tsU = fogInstance.Shape == VIVID_LFV_SHAPE_BOX
        ? VividRayIntersectUnitBox(rayPosU, rayDirU)
        : VividRayIntersectSphere(rayPosU, rayDirU, float4(0.0f, 0.0f, 0.0f, 1.0f));

    // Clamp to global LFV start distance.
    tsU = max(_LfvBehaviorParams.zz * invMetersPerUnit, tsU);

    // Clamp to scene depth buffer distance.
    float3 viewToDepthU = depthBufferPosU - rayPosU;
    float lengthDepthBufferU = length(viewToDepthU);
    tsU = min(tsU, lengthDepthBufferU);

    if (any(tsU > 0.0f))
    {
        if (excludeVolumetricFogRange && _LfvBehaviorParams.y > 0.5f && _VolFogGridZParams.w > 0.5f)
        {
            float cosAngle = dot(camRayRelWorldDir, _FogCameraForwardWS.xyz);
            float invCosAngle = cosAngle > 0.0001f ? rcp(cosAngle) : 0.0f;
            float excludeDistU = _VolFogInvGridSize.w * invCosAngle * invMetersPerUnit;
            tsU = max(tsU, excludeDistU);
        }

        float rayTracedLengthU = max(0.0f, abs(tsU.y - tsU.x));
        if (rayTracedLengthU > 0.0f)
        {
            VividLocalFogData fogData = VividLocalFogVolumeEvaluateAnalyticalIntegral(
                fogInstance,
                rayPosU + rayDirU * tsU.x,
                rayDirU,
                rayTracedLengthU,
                metersPerUnit);

            float dirShadow = 1.0f;
        #if defined(VIVID_LFV_USE_VSM_SHADOW)
            if (_VolFogShadowAndMisc.x > 0.5f && _VSMWorldSampleEnabled != 0)
            {
                // Clip shadow sampling segment to the active height-fog slab (density > ~1%) so all 8 taps concentrate
                // inside actual fog rather than empty sunlit air above HeightFogOffset, and jitter with IGN to eliminate
                // discrete raymarch banding shells.
                float tShadow0 = tsU.x;
                float tShadow1 = tsU.y;
                if (fogInstance.HeightFogExtinction > 0.0f && fogInstance.HeightFogFalloff > 1e-4f)
                {
                    float yCeiling = fogInstance.HeightFogOffset + (4.6f / fogInstance.HeightFogFalloff);
                    float y0 = rayPosU.y + rayDirU.y * tShadow0;
                    float y1 = rayPosU.y + rayDirU.y * tShadow1;
                    if (y0 > yCeiling && y1 > yCeiling)
                    {
                        tShadow1 = tShadow0;
                    }
                    else if (abs(rayDirU.y) > 1e-5f)
                    {
                        float tPlane = (yCeiling - rayPosU.y) / rayDirU.y;
                        if (y0 > yCeiling)
                            tShadow0 = max(tShadow0, tPlane);
                        else if (y1 > yCeiling)
                            tShadow1 = min(tShadow1, tPlane);
                    }
                }

                float shadowSegLenU = max(0.0f, tShadow1 - tShadow0);
                if (shadowSegLenU > 1e-5f)
                {
                    float shadowWeightedSum = 0.0f;
                    float weightSum = 0.0f;
                    float jitter = saturate(shadowJitter);
                    [unroll]
                    for (uint sIdx = 0u; sIdx < 8u; ++sIdx)
                    {
                        float fracT = ((float)sIdx + jitter) * (1.0f / 8.0f);
                        float tU = tShadow0 + shadowSegLenU * fracT;
                        float3 samplePosU = rayPosU + rayDirU * tU;

                        float radialW = 0.0f;
                        if (fogInstance.RadialFogExtinction > 0.0f)
                        {
                            radialW = fogInstance.Shape == VIVID_LFV_SHAPE_BOX
                                ? fogInstance.RadialFogExtinction * VividEvaluateUnitBoxFade(samplePosU, fogInstance.BoxEdgeFade)
                                : fogInstance.RadialFogExtinction * saturate(1.0f - dot(samplePosU, samplePosU));
                        }
                        float heightW = fogInstance.HeightFogExtinction > 0.0f
                            ? fogInstance.HeightFogExtinction * exp(clamp(-fogInstance.HeightFogFalloff * (samplePosU.y - fogInstance.HeightFogOffset), -80.0f, 80.0f))
                            : 0.0f;
                        float trS = exp(-radialW);
                        float thS = exp(-heightW);
                        float sampleWeight = (1.0f - trS) * (1.0f - thS);

                        if (sampleWeight > 1e-5f)
                        {
                            float3 sampleWorldPos = _FogCameraPositionWS.xyz + camRayRelWorldDir * (tU * metersPerUnit);
                            float vis = VividSampleDirectionalVSMWorldSpace(sampleWorldPos, _LfvDirLightDir.xyz, 0.0f, 0.0f);
                            shadowWeightedSum += vis * sampleWeight;
                            weightSum += sampleWeight;
                        }
                    }
                    dirShadow = weightSum > 1e-5f ? (shadowWeightedSum / weightSum) : 0.0f;
                }
            }
        #endif

            luminanceColor = VividLocalFogVolumeEvaluateInScattering(fogInstance, fogData, camRayRelWorldDir, skyLightingLinear, dirShadow);
            transmittance = 1.0f - fogData.Coverage;
        }
    }

    return float4(luminanceColor, transmittance);
}

// Evaluates all culled LocalFogVolume instances in a 128x128 screen tile (back-to-front order).
// Returns float4(UnexposedLuminanceRGB, Transmittance).
float4 VividGetLFVContribution(
    StructuredBuffer<VividLocalFogVolumePackedInstance> lfvInstancesBuffer,
    Texture2DArray<uint> lfvTileDataTex,
    uint2 tilePos,
    float3 depthBufferRelWorldPos,
    float3 skyLightingLinear,
    bool excludeVolumetricFogRange,
    out uint outLfvCount,
    float shadowJitter = 0.5f)
{
    uint2 tileRes = uint2((uint)_LfvTileParams.x, (uint)_LfvTileParams.y);
    if (_LfvTileParams.w <= 0.5f || tileRes.x == 0u || tileRes.y == 0u)
    {
        outLfvCount = 0u;
        return float4(0.0f, 0.0f, 0.0f, 1.0f);
    }

    uint2 clampedTile = min(tilePos, tileRes - 1u);
    outLfvCount = min(lfvTileDataTex.Load(int4(clampedTile, 0, 0)), VIVID_LFV_MAX_INSTANCES_PER_TILE);
    if (outLfvCount == 0u)
        return float4(0.0f, 0.0f, 0.0f, 1.0f);

    float3 camRayDir = normalize(depthBufferRelWorldPos);
    float3 lfvLuminance = 0.0f;
    float lfvTransmittance = 1.0f;

    [loop]
    for (uint i = 0u; i < outLfvCount; ++i)
    {
        uint instanceIndex = lfvTileDataTex.Load(int4(clampedTile, 1 + (int)i, 0));
        float4 contrib = VividGetLFVInstanceContribution(
            lfvInstancesBuffer,
            instanceIndex,
            camRayDir,
            depthBufferRelWorldPos,
            skyLightingLinear,
            excludeVolumetricFogRange,
            shadowJitter);

        lfvLuminance = lfvLuminance * contrib.a + contrib.rgb;
        lfvTransmittance *= contrib.a;
    }

    return float4(lfvLuminance, lfvTransmittance);
}

#endif // VIVIDRP_LOCAL_FOG_VOLUME_COMMON_INCLUDED
