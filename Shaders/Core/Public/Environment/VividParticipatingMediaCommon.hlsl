#ifndef VIVIDRP_PARTICIPATING_MEDIA_COMMON_INCLUDED
#define VIVIDRP_PARTICIPATING_MEDIA_COMMON_INCLUDED

// Verbatim logic port of UE 5.7.4 ParticipatingMediaCommon.ush (SHA256: 8603DF1130D6B54D)
// and sphere intersection utilities from SkyAtmosphere.usf / Common.ush.
// Deviation: Function names prefixed with Vivid to avoid collision with Unity CoreRP VolumeRendering.hlsl.

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"

#define VIVID_PARTICIPATING_MEDIA_MIN_MFP_METER     0.000000000001f
#define VIVID_PARTICIPATING_MEDIA_MIN_EXTINCTION    0.000000000001f
#define VIVID_PARTICIPATING_MEDIA_MIN_TRANSMITTANCE 0.000000000001f

float VividIsotropicPhase()
{
    return 1.0f / (4.0f * PI);
}

// Follows PBRT convention (UE 5.7.4 ParticipatingMediaCommon.ush:91-98).
// CosTheta = dot(wi, wo) where wi is direction to light and wo is view direction from eye into scene;
// pass -CosTheta when wi and wo are both outward directions for forward scattering peak at G > 0.
float VividHenyeyGreensteinPhase(float G, float CosTheta)
{
    float Numer = 1.0f - G * G;
    float Denom = 1.0f + G * G + 2.0f * G * CosTheta;
    return Numer / (4.0f * PI * Denom * sqrt(max(Denom, 1e-12f)));
}

// UE 5.7.4 ParticipatingMediaCommon.ush:100-104.
float VividRayleighPhase(float CosTheta)
{
    float Factor = 3.0f / (16.0f * PI);
    return Factor * (1.0f + CosTheta * CosTheta);
}

// UE 5.7.4 ParticipatingMediaCommon.ush:107-117.
float VividSchlickPhaseFromK(float K, float CosTheta)
{
    const float SchlickPhaseFactor = 1.0f + K * CosTheta;
    return (1.0f - K * K) / (4.0f * PI * SchlickPhaseFactor * SchlickPhaseFactor);
}

float VividSchlickPhase(float G, float CosTheta)
{
    const float K = 1.55f * G - 0.55f * G * G * G;
    return VividSchlickPhaseFromK(K, CosTheta);
}

// Verbatim port of UE RayIntersectSphere (Common.ush / RayTracingCommon):
// Returns float2(t0, t1) along RayOrigin + t * RayDirection intersecting Sphere (xyz = center, w = radius),
// or float2(-1, -1) if no intersection.
float2 VividRayIntersectSphere(float3 RayOrigin, float3 RayDirection, float4 Sphere)
{
    float3 LocalPosition = RayOrigin - Sphere.xyz;
    float LocalPositionSqr = dot(LocalPosition, LocalPosition);

    float3 QuadraticCoef;
    QuadraticCoef.x = dot(RayDirection, RayDirection);
    QuadraticCoef.y = 2.0f * dot(RayDirection, LocalPosition);
    QuadraticCoef.z = LocalPositionSqr - Sphere.w * Sphere.w;

    float Discriminant = QuadraticCoef.y * QuadraticCoef.y - 4.0f * QuadraticCoef.x * QuadraticCoef.z;

    float2 Intersections = -1.0f;

    [flatten]
    if (Discriminant >= 0.0f)
    {
        float SqrtDiscriminant = sqrt(Discriminant);
        Intersections = (-QuadraticCoef.y + float2(-1.0f, 1.0f) * SqrtDiscriminant) / (2.0f * QuadraticCoef.x);
    }

    return Intersections;
}

// Verbatim port of UE 5.7.4 SkyAtmosphere.usf:140-158.
float VividRaySphereIntersectNearest(float3 RayOrigin, float3 RayDir, float3 SphereCenter, float SphereRadius)
{
    float2 Sol = VividRayIntersectSphere(RayOrigin, RayDir, float4(SphereCenter, SphereRadius));
    float Sol0 = Sol.x;
    float Sol1 = Sol.y;
    if (Sol0 < 0.0f && Sol1 < 0.0f)
    {
        return -1.0f;
    }
    if (Sol0 < 0.0f)
    {
        return max(0.0f, Sol1);
    }
    else if (Sol1 < 0.0f)
    {
        return max(0.0f, Sol0);
    }
    return max(0.0f, min(Sol0, Sol1));
}

#endif // VIVIDRP_PARTICIPATING_MEDIA_COMMON_INCLUDED
