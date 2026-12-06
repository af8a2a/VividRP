#ifndef VIVIDRP_LTC_AREA_LIGHT_INCLUDED
#define VIVIDRP_LTC_AREA_LIGHT_INCLUDED

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/CommonLighting.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/AreaLighting.hlsl"

TEXTURE2D_ARRAY(_LtcData);

#define VIVID_LTC_LUT_SIZE (64)
#define VIVID_LTC_LIGHTING_MODEL_GGX 0u
#define VIVID_LTC_LIGHTING_MODEL_DISNEY_DIFFUSE 1u
#define VIVID_LTC_LIGHTING_MODEL_CHARLIE 2u

float3x3 SampleLtcMatrix(float perceptualRoughness, float clampedNdotV, uint bsdfIndex)
{
    float2 uv = Remap01ToHalfTexelCoord(float2(perceptualRoughness, sqrt(1.0 - clampedNdotV)), VIVID_LTC_LUT_SIZE);

    float3x3 invM = 0.0;
    invM._m22 = 1.0;
    invM._m00_m02_m11_m20 = SAMPLE_TEXTURE2D_ARRAY_LOD(_LtcData, sampler_LinearClamp, uv, bsdfIndex, 0);
    return invM;
}

float4 EvaluateLTC_Area(
    bool isRectLight,
    float3 center,
    float3 right,
    float3 up,
    float halfLength,
    float halfHeight,
    float3x3 invM)
{
    float3 ortho = cross(center, right);
    float orthoSq = dot(ortho, ortho);
    bool quit = orthoSq <= 1e-6f;
    quit = quit || (center.z + halfLength * abs(right.z) + halfHeight * abs(up.z) <= 0.0f);

    float4 ltcValue = float4(1.0, 1.0, 1.0, 0.0);

    if (quit)
        return ltcValue;

    float3 C = mul(invM, center);
    float3 A = mul(invM, right);
    float3 B = mul(invM, up);

    if (C.z + halfLength * abs(A.z) + halfHeight * abs(B.z) <= 0.0f)
        return ltcValue;

    if (isRectLight)
    {
        float4x3 lightVerts;
        lightVerts[0] = C - halfLength * A - halfHeight * B;
        lightVerts[1] = lightVerts[0] + (2.0 * halfHeight) * B;
        lightVerts[2] = lightVerts[1] + (2.0 * halfLength) * A;
        lightVerts[3] = lightVerts[2] - (2.0 * halfHeight) * B;

        float3 formFactor;
        ltcValue.a = PolygonIrradiance(lightVerts, formFactor);
        return ltcValue;
    }

    float widthFactor = ComputeLineWidthFactor(invM, ortho, orthoSq);
    ltcValue.a = I_diffuse_line(C, A, halfLength) * widthFactor;
    return ltcValue;
}

// Scalar-Z edge integral matching CoreRP ComputeEdgeFactor().z identically,
// while skipping cross.xy and skipping rsqrt() whenever V1oV2 >= 0 (acute edges).
float VividComputeEdgeFactorZ(float3 V1, float3 V2)
{
    float V1oV2 = dot(V1, V2);
    float crossZ = V1.x * V2.y - V1.y * V2.x;
    float x = abs(V1oV2);
    float y = HALF_PI + x * (-0.99991f + x * (0.783393f + x * (-0.649178f + x * (0.510589f + x * (-0.326137f + x * (0.137528f + x * -0.0270813f))))));
    if (V1oV2 < 0.0f)
    {
        float sqLen = saturate(1.0f - V1oV2 * V1oV2);
        y = rsqrt(max(FLT_EPS, sqLen)) * PI - y;
    }
    return crossZ * y;
}

// Fast unclipped 4-vertex scalar-Z quad irradiance when all corners are above horizon,
// falling back to CoreRP PolygonIrradiance when horizon clipping is required.
float VividEvaluateQuadIrradiance(float4x3 L)
{
    if (min(min(L[0].z, L[1].z), min(L[2].z, L[3].z)) > 0.0f)
    {
        float3 v0 = normalize(L[0]);
        float3 v1 = normalize(L[1]);
        float3 v2 = normalize(L[2]);
        float3 v3 = normalize(L[3]);
        float fz = VividComputeEdgeFactorZ(v0, v1)
                 + VividComputeEdgeFactorZ(v1, v2)
                 + VividComputeEdgeFactorZ(v2, v3)
                 + VividComputeEdgeFactorZ(v3, v0);
        return max(0.0f, INV_TWO_PI * fz);
    }

    float3 formFactor;
    return PolygonIrradiance(L, formFactor);
}

// Joint diffuse (identity LTC) + specular LTC evaluation sharing horizon culling and
// ortho cross-product, skipping identity matrix multiplies and zero-weight lobes.
void EvaluateLTC_AreaPair(
    bool isRectLight,
    float3 center,
    float3 right,
    float3 up,
    float halfLength,
    float halfHeight,
    float3x3 specInvM,
    bool evaluateDiffuse,
    bool evaluateSpecular,
    out float diffuseIntegral,
    out float specularIntegral)
{
    diffuseIntegral = 0.0f;
    specularIntegral = 0.0f;

    float3 ortho = cross(center, right);
    float orthoSq = dot(ortho, ortho);
    if (orthoSq <= 1e-6f
        || (center.z + halfLength * abs(right.z) + halfHeight * abs(up.z) <= 0.0f))
    {
        return;
    }

    if (evaluateDiffuse)
    {
        if (isRectLight)
        {
            float4x3 lightVerts;
            lightVerts[0] = center - halfLength * right - halfHeight * up;
            lightVerts[1] = lightVerts[0] + (2.0 * halfHeight) * up;
            lightVerts[2] = lightVerts[1] + (2.0 * halfLength) * right;
            lightVerts[3] = lightVerts[2] - (2.0 * halfHeight) * up;

            diffuseIntegral = VividEvaluateQuadIrradiance(lightVerts);
        }
        else
        {
            // For identity invM, ComputeLineWidthFactor(I, ortho, orthoSq) == 1.0 identically.
            diffuseIntegral = I_diffuse_line(center, right, halfLength);
        }
    }

    if (evaluateSpecular)
    {
        float3 C = mul(specInvM, center);
        float3 A = mul(specInvM, right);
        float3 B = mul(specInvM, up);

        if (C.z + halfLength * abs(A.z) + halfHeight * abs(B.z) > 0.0f)
        {
            if (isRectLight)
            {
                float4x3 lightVerts;
                lightVerts[0] = C - halfLength * A - halfHeight * B;
                lightVerts[1] = lightVerts[0] + (2.0 * halfHeight) * B;
                lightVerts[2] = lightVerts[1] + (2.0 * halfLength) * A;
                lightVerts[3] = lightVerts[2] - (2.0 * halfHeight) * B;

                specularIntegral = VividEvaluateQuadIrradiance(lightVerts);
            }
            else
            {
                float widthFactor = ComputeLineWidthFactor(specInvM, ortho, orthoSq);
                specularIntegral = I_diffuse_line(C, A, halfLength) * widthFactor;
            }
        }
    }
}

#endif
