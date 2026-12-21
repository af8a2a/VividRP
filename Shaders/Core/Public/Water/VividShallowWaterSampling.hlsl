#ifndef VIVID_SHALLOW_WATER_SAMPLING_INCLUDED
#define VIVID_SHALLOW_WATER_SAMPLING_INCLUDED

// ============================================================================
// VividRP Shallow Water & Interactive Fluid Disturbance Sampling Library
//
// Provides:
//   1. Unified Shallow Water Equation (SWE) / Heightfield Ripple sampling
//      (per-material _RippleFieldMap or future global _VividShallowWaterField
//       enabled via VIVID_SHALLOW_WATER_GLOBAL_FIELD).
//   2. Multi-scale analytical Gerstner swell + wind-coupled capillary ripples.
//   3. Projected underwater caustics & organic shoreline/disturbance foam noise.
//   4. Physical water optics (dielectric Fresnel, Beer-Lambert absorption,
//      Henyey-Greenstein underwater forward scattering).
// ============================================================================

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/GlobalSamplers.hlsl"

struct VividShallowWaterSample
{
    float heightOffset;  // Signed surface height displacement (meters)
    float2 slopeXZ;      // Surface height gradient (dh/dx, dh/dz)
    float foam;          // Disturbance foam / crest energy (0..1)
    float mask;          // Coverage weight inside simulation bounds (0..1)
};

#if defined(VIVID_SHALLOW_WATER_GLOBAL_FIELD)
Texture2D<float4> _VividShallowWaterField;
float4 _VividShallowWaterBounds; // (minX, minZ, invSizeX, invSizeZ)
float4 _VividShallowWaterParams; // (activeFlag, heightScale, normalScale, foamScale)
float4 _VividShallowWaterTexel;  // (texelU, texelV, worldCellSizeX, worldCellSizeZ)
#endif

// Smooth radial fade near the simulation domain perimeter (eliminates straight rectangular seams on vast water).
float VividShallowWaterDomainMask(float2 uv)
{
    float radialDist = length(uv * 2.0f - 1.0f);
    float radialMask = smoothstep(1.0f, 0.78f, radialDist);
    float2 edgeDist = min(uv, 1.0f - uv);
    float boxSafety = smoothstep(0.0f, 0.03f, min(edgeDist.x, edgeDist.y));
    return radialMask * boxSafety;
}

// Samples a 2D shallow-water heightfield RT:
//   R = signed height offset (m)
//   G,B = either precomputed (dh/dx, dh/dz) when packedGradient > 0.5, or horizontal velocity (u, v)
//   A = disturbance foam / splash mask (0..1)
VividShallowWaterSample VividSampleHeightFieldRT(
    Texture2D<float4> fieldTex,
    float4 worldBounds,       // (minX, minZ, invSizeX, invSizeZ)
    float4 texelInfo,         // (texelU, texelV, worldCellX, worldCellZ)
    float3 worldPos,
    float heightScale,
    float normalScale,
    float foamScale,
    float packedGradient)
{
    VividShallowWaterSample result;
    result.heightOffset = 0.0f;
    result.slopeXZ = 0.0f.xx;
    result.foam = 0.0f;
    result.mask = 0.0f;

    if (worldBounds.z <= 1e-6f || worldBounds.w <= 1e-6f)
        return result;

    float2 uv = (worldPos.xz - worldBounds.xy) * worldBounds.zw;
    if (any(uv <= 0.0f) || any(uv >= 1.0f))
        return result;

    float mask = VividShallowWaterDomainMask(uv);
    if (mask <= 1e-4f)
        return result;

    float4 center = fieldTex.SampleLevel(sampler_LinearClamp, uv, 0);
    float2 slopeXZ;
    if (packedGradient > 0.5f)
    {
        slopeXZ = center.gb;
    }
    else
    {
        float2 du = float2(max(texelInfo.x, 1e-4f), 0.0f);
        float2 dv = float2(0.0f, max(texelInfo.y, 1e-4f));
        float hL = fieldTex.SampleLevel(sampler_LinearClamp, saturate(uv - du), 0).r;
        float hR = fieldTex.SampleLevel(sampler_LinearClamp, saturate(uv + du), 0).r;
        float hD = fieldTex.SampleLevel(sampler_LinearClamp, saturate(uv - dv), 0).r;
        float hU = fieldTex.SampleLevel(sampler_LinearClamp, saturate(uv + dv), 0).r;

        float inv2Dx = 0.5f / max(texelInfo.z, 1e-3f);
        float inv2Dz = 0.5f / max(texelInfo.w, 1e-3f);
        slopeXZ = float2((hR - hL) * inv2Dx, (hU - hD) * inv2Dz);
    }

    result.heightOffset = center.r * heightScale * mask;
    result.slopeXZ = slopeXZ * normalScale * mask;
    result.foam = saturate(center.a * foamScale * mask);
    result.mask = mask;
    return result;
}

#if defined(VIVID_SHALLOW_WATER_GLOBAL_FIELD)
VividShallowWaterSample VividSampleGlobalShallowWater(float3 worldPos)
{
    VividShallowWaterSample empty;
    empty.heightOffset = 0.0f;
    empty.slopeXZ = 0.0f.xx;
    empty.foam = 0.0f;
    empty.mask = 0.0f;

    if (_VividShallowWaterParams.x <= 0.5f)
        return empty;

    return VividSampleHeightFieldRT(
        _VividShallowWaterField,
        _VividShallowWaterBounds,
        _VividShallowWaterTexel,
        worldPos,
        _VividShallowWaterParams.y,
        _VividShallowWaterParams.z,
        _VividShallowWaterParams.w,
        1.0f);
}
#endif

// ============================================================================
// Procedural Value Noise, Capillary Ripples & Underwater Caustics
// ============================================================================

float VividWaterHash21(float2 p)
{
    p = frac(p * float2(123.34f, 456.21f));
    p += dot(p, p + 45.32f);
    return frac(p.x * p.y);
}

float2 VividWaterHash22(float2 p)
{
    float3 p3 = frac(float3(p.xyx) * float3(0.1031f, 0.1030f, 0.0973f));
    p3 += dot(p3, p3.yzx + 33.33f);
    return frac((p3.xx + p3.yz) * p3.zy);
}

// Smooth value noise returning (value, d/dx, d/dy) for analytical surface normal synthesis.
float3 VividWaterValueNoiseGrad(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    float2 u = f * f * (3.0f - 2.0f * f);
    float2 du = 6.0f * f * (1.0f - f);

    float a = VividWaterHash21(i + float2(0.0f, 0.0f));
    float b = VividWaterHash21(i + float2(1.0f, 0.0f));
    float c = VividWaterHash21(i + float2(0.0f, 1.0f));
    float d = VividWaterHash21(i + float2(1.0f, 1.0f));

    float k0 = a;
    float k1 = b - a;
    float k2 = c - a;
    float k3 = a - b - c + d;

    float val = k0 + k1 * u.x + k2 * u.y + k3 * u.x * u.y;
    float2 grad = du * float2(k1 + k3 * u.y, k2 + k3 * u.x);
    return float3(val, grad);
}

// 4-wave directional Gerstner swell suitable for shallow courtyard pools and ponds.
void VividEvaluateShallowSwell(
    float2 worldXZ,
    float time,
    float2 windDirXZ,
    float amplitude,
    float frequency,
    out float heightOffset,
    out float2 slopeXZ)
{
    heightOffset = 0.0f;
    slopeXZ = 0.0f.xx;

    if (amplitude <= 1e-5f)
        return;

    float2 d0 = normalize(windDirXZ + float2(0.25f, 0.15f));
    float2 d1 = normalize(float2(-d0.y * 0.78f + d0.x * 0.62f, d0.x * 0.78f + d0.y * 0.62f));
    float2 d2 = normalize(float2(d0.x * 0.85f + d0.y * 0.52f, -d0.x * 0.52f + d0.y * 0.85f));
    float2 d3 = normalize(float2(-d0.x * 0.40f - d0.y * 0.91f, d0.x * 0.91f - d0.y * 0.40f));

    const float kScale[4] = { 1.00f, 1.47f, 2.23f, 3.31f };
    const float aScale[4] = { 0.44f, 0.28f, 0.17f, 0.11f };
    const float sScale[4] = { 1.15f, 1.55f, 2.05f, 2.65f };
    float2 dirs[4] = { d0, d1, d2, d3 };

    [unroll]
    for (int i = 0; i < 4; i++)
    {
        float k = frequency * kScale[i];
        float a = amplitude * aScale[i];
        float phase = dot(dirs[i], worldXZ) * k - time * sScale[i];
        float s, c;
        sincos(phase, s, c);
        heightOffset += a * s;
        slopeXZ += dirs[i] * (a * k * c);
    }
}

// Multi-octave advected capillary micro-ripples returning analytical slope (dh/dx, dh/dz).
float2 VividEvaluateProceduralCapillarySlope(
    float2 worldXZ,
    float time,
    float2 flowDirXZ,
    float scale,
    float speed)
{
    float2 uv0 = worldXZ * scale + flowDirXZ * (time * speed);
    float2 uv1 = worldXZ * (scale * 1.93f) - float2(flowDirXZ.y, -flowDirXZ.x) * (time * speed * 1.31f);
    float2 uv2 = worldXZ * (scale * 3.71f) + (flowDirXZ * 0.6f + float2(-0.5f, 0.86f) * 0.4f) * (time * speed * 1.85f);

    float3 n0 = VividWaterValueNoiseGrad(uv0);
    float3 n1 = VividWaterValueNoiseGrad(uv1 + 17.3f);
    float3 n2 = VividWaterValueNoiseGrad(uv2 + 41.7f);

    return n0.yz * 0.52f + n1.yz * 0.32f + n2.yz * 0.16f;
}

// Dual-layer animated Voronoi ridge caustics projected in world XZ space.
float VividEvaluateVoronoiCausticLayer(float2 uv, float time)
{
    float2 g = floor(uv);
    float2 f = frac(uv);
    float minDist1 = 8.0f;
    float minDist2 = 8.0f;

    [unroll]
    for (int y = -1; y <= 1; y++)
    {
        [unroll]
        for (int x = -1; x <= 1; x++)
        {
            float2 lattice = float2((float)x, (float)y);
            float2 rnd = VividWaterHash22(g + lattice);
            float2 offset = 0.5f + 0.42f * sin(time + 6.2831853f * rnd);
            float2 diff = lattice + offset - f;
            float dist = dot(diff, diff);
            if (dist < minDist1)
            {
                minDist2 = minDist1;
                minDist1 = dist;
            }
            else if (dist < minDist2)
            {
                minDist2 = dist;
            }
        }
    }

    float edge = sqrt(minDist2) - sqrt(minDist1);
    float ridge = saturate(1.0f - edge * 3.1f);
    float ridge2 = ridge * ridge;
    return ridge2 * ridge2 * ridge2;
}

float VividEvaluateShallowCaustics(float2 seabedXZ, float2 flowDirXZ, float time, float scale, float speed)
{
    float2 p0 = seabedXZ * scale + flowDirXZ * (time * speed * 0.32f);
    float2 p1 = seabedXZ * (scale * 1.31f) - float2(flowDirXZ.y, -flowDirXZ.x) * (time * speed * 0.24f) + float2(7.13f, 3.71f);
    float c0 = VividEvaluateVoronoiCausticLayer(p0, time * speed);
    float c1 = VividEvaluateVoronoiCausticLayer(p1, time * speed * 1.23f + 2.1f);
    return saturate((c0 + c1) * 0.38f + c0 * c1 * 1.45f);
}

// Organic dual-octave foam cellular breakup noise.
float VividEvaluateWaterFoamNoise(float2 worldXZ, float2 flowDirXZ, float time, float scale)
{
    float n0 = VividWaterValueNoiseGrad(worldXZ * scale + flowDirXZ * (time * 0.25f)).x;
    float n1 = VividWaterValueNoiseGrad(worldXZ * (scale * 2.45f) - flowDirXZ * (time * 0.35f) + 13.7f).x;
    return saturate(n0 * 0.62f + n1 * 0.38f);
}

// ============================================================================
// Physical Water Optical Functions
// ============================================================================

// Exact unpolarized dielectric Fresnel reflectance for water/air interface (IOR ~ 1.333).
float VividWaterFresnelDielectric(float cosThetaI, float ior)
{
    float c = saturate(cosThetaI);
    float g2 = ior * ior - 1.0f + c * c;
    if (g2 <= 0.0f)
        return 1.0f;
    float g = sqrt(g2);
    float a = (g - c) / max(g + c, 1e-6f);
    float b = (c * (g + c) - 1.0f) / max(c * (g - c) + 1.0f, 1e-6f);
    return saturate(0.5f * a * a * (1.0f + b * b));
}

// Beer-Lambert exponential spectral transmittance through water column pathLength (meters).
float3 VividWaterBeerLambert(float3 absorptionColor, float absorptionDepth, float pathLength)
{
    float3 clampedColor = clamp(absorptionColor, 1e-3f.xxx, 0.999f.xxx);
    float clampedDepth = max(absorptionDepth, 1e-3f);
    float3 sigma = -log(clampedColor) / clampedDepth;
    return exp(-sigma * max(pathLength, 0.0f));
}

// Henyey-Greenstein phase function for underwater sunlit forward scattering.
float VividWaterHenyeyGreenstein(float cosTheta, float g)
{
    float gClamped = clamp(g, -0.92f, 0.92f);
    float g2 = gClamped * gClamped;
    float denom = max(1.0f + g2 - 2.0f * gClamped * cosTheta, 1e-3f);
    return (1.0f - g2) / (4.0f * PI * denom * sqrt(denom));
}

#endif // VIVID_SHALLOW_WATER_SAMPLING_INCLUDED
