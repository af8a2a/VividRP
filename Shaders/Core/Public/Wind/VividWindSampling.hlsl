#ifndef VIVID_WIND_SAMPLING_INCLUDED
#define VIVID_WIND_SAMPLING_INCLUDED

// ============================================================================
// VividRP Unified World Wind Sampling Library (L0 Analytic + L1 2-Cascade 3D Clipmap)
// Shared by FluidSmoke, GPU Particles, and future Foliage / Hair systems.
// Byte-for-byte mirror of Runtime/SubSystem/Wind/VividWindShaderParams.cs
// ============================================================================

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/GlobalSamplers.hlsl"

#define VIVID_WIND_MODE_DIRECTIONAL 0
#define VIVID_WIND_MODE_SPHERICAL   1
#define VIVID_WIND_MODE_VORTEX      2

#define VIVID_WIND_SHAPE_SPHERE 0
#define VIVID_WIND_SHAPE_BOX    1

#define VIVID_WIND_FLAG_HAS_GLOBAL_WIND   (1u << 0)
#define VIVID_WIND_FLAG_HAS_CLIPMAP       (1u << 1)
#define VIVID_WIND_FLAG_HAS_GLOBAL_SDF    (1u << 2)
#define VIVID_WIND_FLAG_HAS_VALID_HISTORY (1u << 3)

#define VIVID_WIND_MAX_LOCAL_ZONES 32u

// 96 bytes (6 x float4) - mirrors VividLocalWindZoneGpuData
struct VividLocalWindZoneData
{
    float4 worldCenterAndMode;
    float4 axisXAndRadius;
    float4 axisYAndShape;
    float4 axisZAndFalloff;
    float4 halfExtentsAndStrength;
    float4 vortexParams;
};

// 256 bytes - mirrors VividWindCB
CBUFFER_START(VividWindCB)
    float4 _WindGlobalDirAndSpeed;
    float4 _WindGustParams;
    float4 _WindTurbulenceParams;
    float4 _WindSimParams;
    float4 _WindNearCenterAndVoxel;
    float4 _WindNearExtentAndPad;
    float4 _WindNearPrevCenterAndPad;
    float4 _WindFarCenterAndVoxel;
    float4 _WindFarExtentAndPad;
    float4 _WindFarPrevCenterAndPad;
    float4 _WindClipmapResolution;
    float4 _WindInvClipmapResolution;
    float4 _WindReserved0;
    float4 _WindReserved1;
    uint4  _WindCountsAndFlags; // x: localZoneCount, y: flags, z: cascadeIndex, w: reserved
    float4 _WindReserved2;
CBUFFER_END

StructuredBuffer<VividLocalWindZoneData> _VividLocalWindZones;
Texture3D<float4> _VividWindClipmapNear;
Texture3D<float4> _VividWindClipmapFar;

// ============================================================================
// Procedural Divergence-Free-Style Wind Turbulence Helper
// ============================================================================

float3 VividWindProceduralTurbulence(float3 worldPos, float simTime, float freqHz, float invScale)
{
    float t = simTime * freqHz * 6.2831853f;
    float3 p = worldPos * invScale;
    float3 a = p + float3(t * 0.71f, t * 0.43f, -t * 0.59f);
    float3 b = p * 1.93f + float3(-t * 0.53f, t * 0.89f, t * 0.37f);

    float3 v0 = float3(
        sin(a.y + cos(a.z)),
        0.45f * sin(a.z + cos(a.x)),
        cos(a.x - sin(a.y)));
    float3 v1 = float3(
        cos(b.z - sin(b.y)),
        0.45f * cos(b.x + sin(b.z)),
        sin(b.y + cos(b.x)));

    return (v0 * 0.65f + v1 * 0.35f);
}

// ============================================================================
// L0 Analytic Wind Evaluation (Global Wind + Gusts + Turbulence + Local Zones)
// ============================================================================

float3 VividEvaluateGlobalWindWS(float3 worldPos)
{
    uint flags = _WindCountsAndFlags.y;
    if ((flags & VIVID_WIND_FLAG_HAS_GLOBAL_WIND) == 0u)
        return float3(0.0f, 0.0f, 0.0f);

    float3 wind = float3(0.0f, 0.0f, 0.0f);
    float simTime = _WindGustParams.w;

    float3 dir = _WindGlobalDirAndSpeed.xyz;
    float speed = _WindGlobalDirAndSpeed.w;

    // Travelling wave gust along wind direction
    float gustAmp = _WindGustParams.x;
    float gustFreq = _WindGustParams.y;
    float invGustScale = _WindGustParams.z;
    float gust = 0.0f;
    if (gustAmp > 1e-5f)
    {
        float travelPhase = dot(worldPos, dir) * invGustScale * 6.2831853f - simTime * gustFreq * 6.2831853f;
        float crossPhase = dot(worldPos, float3(-dir.z, 0.3f, dir.x)) * invGustScale * 2.7f;
        float wave = 0.5f + 0.5f * sin(travelPhase + 0.65f * sin(crossPhase));
        gust = gustAmp * wave;
    }

    wind += dir * (speed + gust);

    float turbAmp = _WindTurbulenceParams.x;
    if (turbAmp > 1e-5f)
    {
        wind += VividWindProceduralTurbulence(worldPos, simTime, _WindTurbulenceParams.y, _WindTurbulenceParams.z) * turbAmp;
    }

    return wind;
}

float3 VividEvaluateLocalWindZonesWS(float3 worldPos)
{
    uint zoneCount = min(_WindCountsAndFlags.x, VIVID_WIND_MAX_LOCAL_ZONES);
    if (zoneCount == 0u)
        return float3(0.0f, 0.0f, 0.0f);

    float3 wind = float3(0.0f, 0.0f, 0.0f);
    float simTime = _WindGustParams.w;

    // Local wind zones (Directional tunnels, Spherical blasts/suction, Vortexes)
    [loop]
    for (uint i = 0u; i < zoneCount; i++)
    {
        VividLocalWindZoneData z = _VividLocalWindZones[i];
        float3 rel = worldPos - z.worldCenterAndMode.xyz;
        int mode = (int)(z.worldCenterAndMode.w + 0.5f);
        int shape = (int)(z.axisYAndShape.w + 0.5f);
        float falloff = max(z.axisZAndFalloff.w, 0.05f);

        float normalizedDist;
        float3 axisX = z.axisXAndRadius.xyz;
        float3 axisY = z.axisYAndShape.xyz;
        float3 axisZ = z.axisZAndFalloff.xyz;

        if (shape == VIVID_WIND_SHAPE_BOX)
        {
            float3 localP = float3(dot(rel, axisX), dot(rel, axisY), dot(rel, axisZ));
            float3 halfExt = max(z.halfExtentsAndStrength.xyz, 1e-4f);
            float3 normAbs = abs(localP) / halfExt;
            normalizedDist = max(normAbs.x, max(normAbs.y, normAbs.z));
        }
        else
        {
            float radius = max(z.axisXAndRadius.w, 1e-4f);
            normalizedDist = length(rel) / radius;
        }

        if (normalizedDist >= 1.0f)
            continue;

        float mask = saturate((1.0f - normalizedDist) / falloff);
        mask = mask * mask * (3.0f - 2.0f * mask);

        float strength = z.halfExtentsAndStrength.w;
        float3 zoneVel = float3(0.0f, 0.0f, 0.0f);

        if (mode == VIVID_WIND_MODE_DIRECTIONAL)
        {
            zoneVel = axisZ * strength;
        }
        else if (mode == VIVID_WIND_MODE_SPHERICAL)
        {
            float dist = length(rel);
            float3 outDir = dist > 1e-4f ? (rel / dist) : axisY;
            zoneVel = outDir * strength;
        }
        else // VIVID_WIND_MODE_VORTEX
        {
            // Project onto plane perpendicular to vortex axisY
            float axial = dot(rel, axisY);
            float3 radialVec = rel - axisY * axial;
            float radialDist = length(radialVec);
            float3 radialDir = radialDist > 1e-4f ? (radialVec / radialDist) : axisX;
            float3 tangentDir = cross(axisY, radialDir);
            // Smooth core spin ramp so axis center stays finite and vortex-like
            float coreRamp = saturate(radialDist / max(z.axisXAndRadius.w * 0.25f, 0.25f));
            zoneVel = tangentDir * (strength * coreRamp)
                    - radialDir * (z.vortexParams.x * coreRamp)
                    + axisY * z.vortexParams.y;
        }

        if (z.vortexParams.z > 1e-5f)
        {
            zoneVel += VividWindProceduralTurbulence(worldPos, simTime, 0.85f, 0.45f) * z.vortexParams.z;
        }

        wind += zoneVel * mask;
    }

    return wind;
}

float3 VividEvaluateAnalyticWindWS(float3 worldPos)
{
    return VividEvaluateGlobalWindWS(worldPos) + VividEvaluateLocalWindZonesWS(worldPos);
}

// ============================================================================
// L1 Unified World Wind Sampling (Near Clipmap -> Far Clipmap -> L0 Analytic)
// ============================================================================

float VividWindCascadeBlendWeight(float3 uvw)
{
    float3 edgeDist = min(uvw, 1.0f - uvw);
    float minEdge = min(edgeDist.x, min(edgeDist.y, edgeDist.z));
    return saturate(minEdge / 0.15f);
}

float3 VividSampleWindVelocityWS(float3 worldPos)
{
    uint flags = _WindCountsAndFlags.y;
    uint zoneCount = _WindCountsAndFlags.x;
    if ((flags & VIVID_WIND_FLAG_HAS_GLOBAL_WIND) == 0u && zoneCount == 0u)
        return float3(0.0f, 0.0f, 0.0f);

    if ((flags & VIVID_WIND_FLAG_HAS_CLIPMAP) == 0u)
        return VividEvaluateAnalyticWindWS(worldPos);

    float3 nearUVW = (worldPos - _WindNearCenterAndVoxel.xyz) / max(2.0f * _WindNearExtentAndPad.xyz, 1e-4f) + 0.5f;
    float nearW = VividWindCascadeBlendWeight(nearUVW);
    if (nearW >= 0.999f)
        return _VividWindClipmapNear.SampleLevel(sampler_LinearClamp, nearUVW, 0.0f).xyz;

    float3 farUVW = (worldPos - _WindFarCenterAndVoxel.xyz) / max(2.0f * _WindFarExtentAndPad.xyz, 1e-4f) + 0.5f;
    float farW = VividWindCascadeBlendWeight(farUVW);

    float3 farOrAnalytic;
    if (farW >= 0.999f)
    {
        farOrAnalytic = _VividWindClipmapFar.SampleLevel(sampler_LinearClamp, farUVW, 0.0f).xyz;
    }
    else if (farW > 0.001f)
    {
        float3 farSample = _VividWindClipmapFar.SampleLevel(sampler_LinearClamp, farUVW, 0.0f).xyz;
        float3 analyticSample = VividEvaluateAnalyticWindWS(worldPos);
        farOrAnalytic = lerp(analyticSample, farSample, farW);
    }
    else
    {
        farOrAnalytic = VividEvaluateAnalyticWindWS(worldPos);
    }

    if (nearW > 0.001f)
    {
        float3 nearSample = _VividWindClipmapNear.SampleLevel(sampler_LinearClamp, nearUVW, 0.0f).xyz;
        return lerp(farOrAnalytic, nearSample, nearW);
    }

    return farOrAnalytic;
}

// Zero-latency responsive wind sampler for fast-moving character/blade wakes (leaves, debris, sparks):
// Uses instantaneous L0 local wind zones for 0-frame attack latency during acceleration/dashes, while
// preserving the L1 3D clipmap's advected residual fluid wake after the disturber moves away.
float3 VividSampleWindVelocityResponsiveWS(float3 worldPos)
{
    float3 clipmapWind = VividSampleWindVelocityWS(worldPos);
    uint zoneCount = min(_WindCountsAndFlags.x, VIVID_WIND_MAX_LOCAL_ZONES);
    if (zoneCount == 0u || (_WindCountsAndFlags.y & VIVID_WIND_FLAG_HAS_CLIPMAP) == 0u)
        return clipmapWind;

    float3 vGlobal = VividEvaluateGlobalWindWS(worldPos);
    float3 vLocal = VividEvaluateLocalWindZonesWS(worldPos);
    float3 vClipWake = clipmapWind - vGlobal;

    float localLenSq = dot(vLocal, vLocal);
    float clipWakeLenSq = dot(vClipWake, vClipWake);
    float3 effectiveWake = localLenSq >= clipWakeLenSq
        ? vLocal
        : lerp(vClipWake, vLocal, 0.25f);
    return vGlobal + effectiveWake;
}

#endif // VIVID_WIND_SAMPLING_INCLUDED
