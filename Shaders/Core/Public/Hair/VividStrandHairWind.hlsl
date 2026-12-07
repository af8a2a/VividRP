#ifndef VIVIDRP_STRAND_HAIR_WIND_HLSL
#define VIVIDRP_STRAND_HAIR_WIND_HLSL

// ============================================================================
// VividRP Shared Strand Hair Wind Displacement Kernel Helper
// Single source of truth consumed identically by:
//   - Shaders/Core/Private/Hair/StrandHairVisibility.compute (Realtime Strand Visibility)
//   - Shaders/Material/Hair/HairDotsVertexUpdate.compute     (DXR Reference Path Tracing DOTS Proxy)
// Guarantees pose parity between Realtime StrandHair and Reference Path Tracing under VividWindSystem.
// ============================================================================

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Wind/VividWindSampling.hlsl"

float3 VividEvaluateHairStrandWindOffsetWS(
    float3 restPosWS,
    float  strandU,
    float  strandRandom,
    float4 windParams,      // x = windInfluence, y = maxDisplacementMeters, z = stiffness, w = flutterAmplitude
    float2 windTimeAndFreq) // x = windSimTime, y = flutterFrequencyHz
{
    float windInfluence = windParams.x;
    float maxWindDisp = windParams.y;
    if (windInfluence <= 1e-4f || maxWindDisp <= 1e-5f || strandU <= 1e-4f)
        return float3(0.0f, 0.0f, 0.0f);

    float3 windVel = VividSampleWindVelocityWS(restPosWS);
    float windSpeed = length(windVel);
    if (windSpeed <= 1e-4f)
        return float3(0.0f, 0.0f, 0.0f);

    float stiffness = max(windParams.z, 0.2f);
    float bendWeight = pow(saturate(strandU), 1.35f + 0.45f * stiffness);
    float3 windDir = windVel / windSpeed;
    float dragMag = maxWindDisp * (1.0f - exp(-windSpeed * windInfluence * 0.12f));
    float3 offsetWS = windDir * (dragMag * bendWeight);

    // Per-strand aerodynamic flutter strictly orthogonal to windDir.
    // Tangent-independent basis guarantees exact C0 continuity across shared vertices of curved/curly
    // DOTS segments and bit-identical pose parity with StrandHairVisibility.compute.
    float flutterAmp = windParams.w;
    if (flutterAmp > 1e-5f)
    {
        float3 refUp = abs(windDir.y) < 0.9f ? float3(0.0f, 1.0f, 0.0f) : float3(1.0f, 0.0f, 0.0f);
        float3 flutterDir = normalize(cross(windDir, refUp));
        float phase = windTimeAndFreq.x * windTimeAndFreq.y * 6.2831853f
                    + strandRandom * 6.2831853f
                    - strandU * 3.14159265f;
        float flutterWave = sin(phase) * 0.65f + cos(phase * 1.83f + strandRandom * 3.7f) * 0.35f;
        offsetWS += flutterDir * (flutterWave * flutterAmp * saturate(windSpeed * 0.25f) * bendWeight);
    }

    return offsetWS;
}

#endif // VIVIDRP_STRAND_HAIR_WIND_HLSL
