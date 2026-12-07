#ifndef VIVIDRP_PARTICLE_LIT_FORWARD_INCLUDED
#define VIVIDRP_PARTICLE_LIT_FORWARD_INCLUDED

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/PunctualLightCommon.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividAreaLightCommon.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividLightFetch.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividProbeVolume.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividSkyLighting.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Shadow/VirtualShadowMap/VividVirtualShadowMapWorldSample.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"

float VividParticleGGXDistribution(float NdotH, float alpha)
{
    float a2 = alpha * alpha;
    float d = (NdotH * NdotH) * (a2 - 1.0) + 1.0;
    return a2 / max(PI * d * d, 1e-6);
}

float VividParticleVisSmithGGX(float NdotV, float NdotL, float alpha)
{
    float a2 = alpha * alpha;
    float lambdaV = NdotL * sqrt(max((-NdotV * a2 + NdotV) * NdotV + a2, 1e-6));
    float lambdaL = NdotV * sqrt(max((-NdotL * a2 + NdotL) * NdotL + a2, 1e-6));
    return 0.5 / max(lambdaV + lambdaL, 1e-5);
}

float3 VividParticleFresnelSchlick(float cosTheta, float3 F0)
{
    float om = saturate(1.0 - cosTheta);
    float om2 = om * om;
    return F0 + (1.0 - F0) * (om2 * om2 * om);
}

void AccumulateParticleLight(
    float3 N,
    float3 V,
    float3 L,
    float3 radiance,
    float3 diffuseColor,
    float3 F0,
    float roughAlpha,
    float wrap,
    float backlitStrength,
    float3 backlitTint,
    inout float3 outLighting)
{
    float rawNdotL = dot(N, L);
    float NdotL = saturate(rawNdotL);
    float wrappedNdotL = saturate((rawNdotL + wrap) / ((1.0 + wrap) * (1.0 + wrap)));
    float NdotV = max(dot(N, V), 1e-4);

    float3 contrib = diffuseColor * (wrappedNdotL * INV_PI);

    if (NdotL > 1e-4)
    {
        float3 H = SafeNormalize(L + V);
        float NdotH = saturate(dot(N, H));
        float VdotH = saturate(dot(V, H));
        float D = VividParticleGGXDistribution(NdotH, roughAlpha);
        float Vis = VividParticleVisSmithGGX(NdotV, NdotL, roughAlpha);
        float3 F = VividParticleFresnelSchlick(VdotH, F0);
        contrib += (D * Vis) * F * NdotL;
    }

    if (backlitStrength > 1e-4)
    {
        float backNdotL = saturate((-rawNdotL + wrap) / (1.0 + wrap));
        float backView = saturate(dot(V, -L));
        float forwardScatter = backView * backView * backView;
        float backlitFactor = lerp(backNdotL, max(backNdotL, forwardScatter), 0.5);
        contrib += diffuseColor * backlitTint * (backlitFactor * backlitStrength * INV_PI);
    }

    outLighting += contrib * radiance;
}

float4 FragLit(Varyings input) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

    clip(input.particleVisible - 0.5);
    float4 albedoSample = SampleParticleLitAlbedo(input.uv) * input.instanceColor;
    ApplyParticleLitAlphaClip(albedoSample.a);

    float softFade = VividEvaluateSoftParticleFade(
        input.positionCS,
        input.positionWS,
        _SoftParticlesEnabled,
        _SoftParticlesNearFadeDistance,
        _SoftParticlesFarFadeDistance);

    float3 geomN = SafeNormalize(input.normalWS);
    float3 N = geomN;
#if defined(_NORMALMAP)
    float2 bumpUV = input.uv * _BumpMap_ST.xy + _BumpMap_ST.zw;
    float3 normalTS = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, bumpUV), _BumpScale);
    float3 geomT = input.tangentWS.xyz - geomN * dot(input.tangentWS.xyz, geomN);
    float tLenSq = dot(geomT, geomT);
    float3 T = tLenSq > 1e-6 ? geomT * rsqrt(tLenSq) : float3(1.0, 0.0, 0.0);
    float3 B = cross(geomN, T) * (input.tangentWS.w < 0.0 ? -1.0 : 1.0);
    N = SafeNormalize(normalTS.x * T + normalTS.y * B + normalTS.z * geomN);
#endif

    float3 V = SafeNormalize(_WorldSpaceCameraPos - input.positionWS);
    float NdotV = saturate(dot(N, V));

    float3 albedo = max(albedoSample.rgb, 0.0.xxx);
    float metallic = saturate(_Metallic);
    float perceptualRoughness = clamp(1.0 - saturate(_Smoothness), 0.08, 1.0);
    float roughAlpha = max(perceptualRoughness * perceptualRoughness, 0.015);
    float3 diffuseColor = albedo * (1.0 - metallic);
    float3 F0 = lerp(float3(0.04, 0.04, 0.04), albedo, metallic);
    float wrap = saturate(_BacklitWrap);
    float backlitStrength = max(_BacklitTranslucency, 0.0);
    float3 backlitTint = max(_BacklitColor.rgb, 0.0.xxx);

    uint2 pixelCoord = (uint2)max(input.positionCS.xy, 0.0.xx);

    float3 totalLighting = 0.0.xxx;

    // 1. Directional Lights + World-Space VSM Shadow
    VividDirectionalLightRange dirLights = VividLight::Directionals();
    DirectionalLightData dl;
    uint dirIdx;
    [loop]
    while (dirLights.Next(dl, dirIdx))
    {
        float3 L = SafeNormalize(dl.directionWS);
        float shadow = 1.0;
        if (_ReceiveShadows > 0.5 && dirLights.IsMain(dirIdx))
            shadow = VividSampleDirectionalVSMWorldSpace(input.positionWS, N, 1.5);
        float3 radiance = max(dl.color, 0.0.xxx) * shadow;
        AccumulateParticleLight(
            N, V, L, radiance, diffuseColor, F0, roughAlpha,
            wrap, backlitStrength, backlitTint, totalLighting);
    }

    // 2. Clustered Local Lights (Point, Spot, Area — including Zone B particle lights)
    VividLightCluster cluster = VividLightCluster::FromPixelWorldPos(pixelCoord, input.positionWS);
    VividLocalLightRange punctuals = cluster.Punctuals();
    PunctualLightData pl;
    [loop]
    while (punctuals.NextPunctual(pl))
    {
        float3 L;
        float4 distances;
        GetVividPunctualLightVectors(input.positionWS, pl, L, distances);
        if (distances.y <= 1e-6)
            continue;

        float atten = VividPunctualLightAttenuationWithDistanceModification(
            pl,
            input.positionWS - pl.positionWS,
            distances);
        if (atten <= 0.0)
            continue;

        float3 radiance = max(pl.color, 0.0.xxx) * atten;
        AccumulateParticleLight(
            N, V, L, radiance, diffuseColor, F0, roughAlpha,
            wrap, backlitStrength, backlitTint, totalLighting);
    }

    VividLocalLightRange areas = cluster.Areas();
    if (areas.HasAny())
    {
        AreaLightData al;
        [loop]
        while (areas.NextArea(al))
        {
            float3 toCenter = al.positionWS - input.positionWS;
            float centerDist = length(toCenter);
            if (centerDist <= 1e-4 || centerDist > max(al.range, 1e-3))
                continue;

            float3 L = toCenter / centerDist;
            float distSq = max(centerDist * centerDist, 1e-4);
            float distRatio = saturate(centerDist / max(al.range, 1e-3));
            float distRatio2 = distRatio * distRatio;
            float rangeFade = saturate(1.0 - distRatio2 * distRatio2);
            float solidAngle = min(max(al.width * max(al.height, 0.05), 0.01), 4.0);
            float3 radiance = max(al.color, 0.0.xxx) * (rcp(distSq) * rangeFade * solidAngle);
            AccumulateParticleLight(
                N, V, L, radiance, diffuseColor, F0, max(roughAlpha, 0.04),
                wrap, backlitStrength, backlitTint, totalLighting);
        }
    }

    // 3. Indirect Diffuse (APV with safe Sky Ambient fallback) + Sky IBL Specular
    float3 indirectDiffuseLight = 0.0.xxx;
    if (VividHasProbeVolumeGI())
        indirectDiffuseLight = max(SampleVividProbeVolume(input.positionWS, N, V, 0xffffffffu, true), 0.0.xxx);
    else if (VividHasSkyIBL())
        indirectDiffuseLight = max(VividSampleAmbientProbe(N), 0.0.xxx);
    totalLighting += diffuseColor * indirectDiffuseLight * INV_PI;

    if (backlitStrength > 1e-4 && VividHasProbeVolumeGI())
    {
        float3 backAmbient = max(SampleVividProbeVolume(input.positionWS, -N, V, 0xffffffffu, true), 0.0.xxx);
        totalLighting += diffuseColor * backlitTint * backAmbient * (backlitStrength * 0.35 * INV_PI);
    }

    if (VividHasSkyIBL())
    {
        float3 R = reflect(-V, N);
        float3 envSpec = VividSampleSkyIBL(R, perceptualRoughness);
        float om = saturate(1.0 - NdotV);
        float om2 = om * om;
        float3 Fenv = F0 + (max(1.0 - perceptualRoughness, F0) - F0) * (om2 * om2 * om);
        totalLighting += envSpec * Fenv;
    }

    // 4. Emission + Soft Particle Fade + Pre-Exposure + Environment Fog
    totalLighting += SampleParticleLitEmission(input.uv) * input.instanceColor.rgb;
    if (any(isnan(totalLighting)) || any(isinf(totalLighting)))
        totalLighting = 0.0.xxx;

    bool isTransparent = _SurfaceType > 0.5;
    bool isAdditive = isTransparent && _BlendMode > 1.5 && _BlendMode <= 2.5;
    bool isPremultiply = isTransparent && _BlendMode > 0.5 && _BlendMode <= 1.5;

    float alpha = albedoSample.a * softFade;
    if (isAdditive || isPremultiply)
        totalLighting *= softFade;

    float3 finalRgb = VividApplyParticleExposureAndFog(
        totalLighting,
        alpha,
        input.positionWS,
        input.positionCS.xy,
        _SurfaceType,
        _BlendMode,
        _ApplyPreExposure,
        _FogEnabled);

    VividApplyParticleHeterogeneousVolumeOcclusion(
        finalRgb,
        alpha,
        input.positionWS,
        input.positionCS.xy,
        _SurfaceType,
        _BlendMode);

    return float4(finalRgb, alpha);
}

#endif // VIVIDRP_PARTICLE_LIT_FORWARD_INCLUDED
