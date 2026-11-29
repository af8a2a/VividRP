#ifndef VIVIDRP_EYE_BSDF_INCLUDED
#define VIVIDRP_EYE_BSDF_INCLUDED

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
#include "VividSubstrateBuffer.hlsl"

// Native Substrate Eye BSDF evaluator (UE5 Substrate EyeBxDF + Jorge Jimenez dual-normal optics).
// Evaluates:
//   1. Wet convex Cornea dielectric GGX specular (corneaNormalWS, F0 from corneaIor ~1.376)
//   2. Concave Iris diffuse + cornea-focused opposite-side crescent caustics (irisNormalWS, irisPlaneNormalWS)
//   3. Sclera diffuse (corneaNormalWS, routed to SubsurfaceScatteringPass via inline Burley SSS payload)

struct VividEyeBSDFResponse
{
    float3 diffuse;
    float3 specular;
    float3 caustics;
};

float VividEyeDielectricF0(float ior)
{
    float clampedIor = max(ior, 1.01f);
    float r = (clampedIor - 1.0f) / (clampedIor + 1.0f);
    return saturate(r * r);
}

float VividEyeFresnelSchlick(float cosTheta, float f0)
{
    float t = 1.0f - saturate(cosTheta);
    float t2 = t * t;
    return f0 + (1.0f - f0) * (t2 * t2 * t);
}

float VividEyeD_GGX(float NdotH, float alpha)
{
    float a2 = alpha * alpha;
    float d = (NdotH * a2 - NdotH) * NdotH + 1.0f;
    return a2 / max(PI * d * d, 1e-7f);
}

float VividEyeV_SmithGGX(float NdotV, float NdotL, float alpha)
{
    float a2 = alpha * alpha;
    float lambdaV = NdotL * sqrt((NdotV - NdotV * a2) * NdotV + a2);
    float lambdaL = NdotV * sqrt((NdotL - NdotL * a2) * NdotL + a2);
    return 0.5f / max(lambdaV + lambdaL, 1e-6f);
}

VividEyeBSDFResponse VividEvaluateEyeDirect(
    VividSubstrateEyeInputs inputs,
    float3 viewDirWS,
    float3 lightDirWS)
{
    VividEyeBSDFResponse resp;
    resp.diffuse = 0.0f.xxx;
    resp.specular = 0.0f.xxx;
    resp.caustics = 0.0f.xxx;

    float3 V = SafeNormalize(viewDirWS);
    float3 L = SafeNormalize(lightDirWS);
    float3 corneaN = SafeNormalize(inputs.corneaNormalWS);
    float3 irisN = SafeNormalize(inputs.irisNormalWS);
    float3 irisPlaneN = SafeNormalize(inputs.irisPlaneNormalWS);

    float irisMask = saturate(inputs.irisMask);
    float f0 = VividEyeDielectricF0(inputs.corneaIor);
    float specRoughness = clamp(lerp(inputs.scleraRoughness, inputs.corneaRoughness, irisMask), 0.015f, 1.0f);
    float alpha = max(specRoughness * specRoughness, 0.0004f);

    float corneaNdotV = max(dot(corneaN, V), 1e-4f);
    float corneaNdotL = dot(corneaN, L);

    // 1. Outer wet cornea / sclera specular reflection
    float F_spec = VividEyeFresnelSchlick(corneaNdotV, f0);
    if (corneaNdotL > 0.0f)
    {
        float3 H = SafeNormalize(V + L);
        float NdotH = saturate(dot(corneaN, H));
        float VdotH = saturate(dot(V, H));
        float D = VividEyeD_GGX(NdotH, alpha);
        float Vis = VividEyeV_SmithGGX(corneaNdotV, corneaNdotL, alpha);
        float F = VividEyeFresnelSchlick(VdotH, f0);
        resp.specular = (D * Vis * F * corneaNdotL).xxx;
    }

    // Energy transmitted past the wet tear-film / cornea interface into iris/sclera
    float transIntoEye = 1.0f - F_spec;

    // 2. Sclera diffuse (sclera micro-normal == corneaN outside limbus; Burley SSS runs downstream)
    float scleraNdotL = saturate(corneaNdotL);
    float3 scleraDiffuse = inputs.diffuseColor * (INV_PI * scleraNdotL * transIntoEye);

    // 3. Recessed concave Iris diffuse + Cornea-to-Iris opposite-side crescent caustics
    // Cornea dome refracts oblique light ~15 deg inward onto the recessed iris plane
    float irisPlaneWrap = saturate((dot(irisPlaneN, L) + 0.24f) / 1.24f);
    float irisNdotL = saturate(dot(irisN, L));

    // Base concave iris diffuse (gently lifted by refracted ambient bounce inside anterior chamber)
    float irisDirectTerm = irisNdotL * irisPlaneWrap;

    // Corneal lens focusing: oblique rays entering the convex cornea converge on the opposite
    // concave wall of the iris (where concave irisN faces L strongly while corneaN is grazing).
    float causticAlignment = saturate(dot(irisN, L));
    float obliqueBoost = lerp(0.55f, 1.35f, saturate(1.0f - saturate(dot(irisPlaneN, L))));
    float causticFocus = pow(causticAlignment, 3.0f)
        * smoothstep(0.04f, 0.50f, irisPlaneWrap)
        * obliqueBoost
        * max(inputs.causticStrength, 0.0f);

    float irisShadow = saturate(inputs.irisShadow);
    float3 irisBaseDiffuse = inputs.diffuseColor * (INV_PI * irisDirectTerm * irisShadow * transIntoEye);
    float3 irisCausticDiffuse = inputs.diffuseColor * (INV_PI * causticFocus * irisShadow * transIntoEye);

    resp.caustics = irisCausticDiffuse * irisMask;
    resp.diffuse = lerp(scleraDiffuse, irisBaseDiffuse + irisCausticDiffuse, irisMask);
    return resp;
}

#endif // VIVIDRP_EYE_BSDF_INCLUDED
