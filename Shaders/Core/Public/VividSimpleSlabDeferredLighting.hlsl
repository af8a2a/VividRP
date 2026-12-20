#ifndef VIVIDRP_SIMPLE_SLAB_DEFERRED_LIGHTING_INCLUDED
#define VIVIDRP_SIMPLE_SLAB_DEFERRED_LIGHTING_INCLUDED

#include "Core.hlsl"
#include "SurfaceSummaryGBuffer.hlsl"
#include "VividSimpleSlabDirectLighting.hlsl"
#include "LightingLoop.hlsl"
#include "VividSkyLighting.hlsl"
#include "VividProbeVolume.hlsl"
#include "VividAreaLightCommon.hlsl"
#include "LTCAreaLight.hlsl"
#include "VividLumenReflectionsCombine.hlsl"

#define VIVID_SIMPLE_SLAB_DEFERRED_LIGHTING_VERSION 5u

struct VividSimpleSlabPreLightData
{
    VividSimpleSlabEnergy energy;
    float nDotV;
    float3 reflectionDirectionWS;
    float3x3 viewNormalBasis;
    float3x3 ltcSpecular;
};

struct VividSimpleSlabIndirectLighting
{
    // Colored, AO-weighted radiance, without emission or pre-exposure.
    float3 diffuse;
    float3 singleScatterSpecular;
    float3 multipleScatterSpecular;
};

struct VividSimpleSlabDeferredLighting
{
    float3 diffuseLighting;
    float3 specularLighting;
    float3 indirectDiffuseLighting;
    float3 indirectSpecularLighting;
    // Only this part of the environment response may be replaced by SSR.
    float3 screenSpaceReplaceableSpecularLighting;
    float3 screenSpaceReflectionFGD;
};

VividSimpleSlabPreLightData VividPrepareSimpleSlabDeferredLighting(
    VividSimpleSlabData slab, float3 viewDirectionWS)
{
    VividSimpleSlabPreLightData data;
    float nDotV = dot(slab.normalWS, viewDirectionWS);
    data.nDotV = nDotV;
    float clampedNdotV = saturate(ClampNdotV(nDotV));
    data.energy = VividLoadSimpleSlabEnergy(slab, viewDirectionWS);
    // Single scattering retains the existing GGX prefilter convention.
    data.reflectionDirectionWS = GetSpecularDominantDir(slab.normalWS,
        reflect(-viewDirectionWS, slab.normalWS), slab.perceptualRoughness, clampedNdotV);
    // Area lighting rejects backfacing views; avoid the V == -N singularity
    // while preparing their otherwise-unused LTC basis.
    data.viewNormalBasis = nDotV > 0.0f
        ? GetOrthoBasisViewNormal(viewDirectionWS, slab.normalWS, nDotV)
        : GetLocalFrame(slab.normalWS);
    data.ltcSpecular = SampleLtcMatrix(slab.perceptualRoughness,
        clampedNdotV, VIVID_LTC_LIGHTING_MODEL_GGX);
    return data;
}

float3 VividSampleSimpleSlabEnvironment(VividLightingLoopContext lightLoop,
    float3 positionWS, float3 normalWS, float3 directionWS, float perceptualRoughness,
    float4 realtimeRoughSpecular = 0.0f, float realtimeGiCoverage = 0.0f, bool useRealtimeRoughSpecular = false,
    float3 lumenSpecular = 0.0f, bool useLumenSpecular = false)
{
    float3 radiance;
    float lumenFadeAlpha = 0.0f;
    // Only fall back to unoccluded Sky IBL when GI coverage actually approaches zero;
    // linearly lerping Sky IBL on small coverage dips (e.g. 0.95..0.99) leaks bright noon sky into shadowed indoor metals.
    float roughSpecCoverage = smoothstep(0.0f, 0.10f, realtimeGiCoverage);
    if (useLumenSpecular)
    {
        float effectiveRoughness = ApplyLumenReflectionSmoothBias(perceptualRoughness);
        lumenFadeAlpha = LumenCombineReflectionsAlpha(effectiveRoughness, false);
        if (lumenFadeAlpha >= 1.0f)
        {
            radiance = lumenSpecular;
        }
        else
        {
            float3 baseEnv;
            if (useRealtimeRoughSpecular && realtimeGiCoverage > 0.0f)
            {
                baseEnv = (roughSpecCoverage >= 1.0f)
                    ? realtimeRoughSpecular.rgb
                    : lerp(VividSampleSkyIBL(directionWS, perceptualRoughness), realtimeRoughSpecular.rgb, roughSpecCoverage);
            }
            else
            {
                baseEnv = VividSampleSkyIBL(directionWS, perceptualRoughness);
            }
            radiance = (lumenFadeAlpha > 0.0f)
                ? (baseEnv * (1.0f - lumenFadeAlpha) + lumenSpecular * lumenFadeAlpha)
                : baseEnv;
        }
    }
    else if (useRealtimeRoughSpecular && realtimeGiCoverage > 0.0f)
    {
        float sharpSkyWeight = (1.0f - smoothstep(0.10f, 0.40f, perceptualRoughness)) * saturate(realtimeRoughSpecular.a);
        if (roughSpecCoverage >= 1.0f && sharpSkyWeight <= 0.0f)
        {
            // Bit-equivalent fast path for rough/diffuse/fuzz lobes (roughness >= 0.40) under Lumen GI:
            // skips the unused trilinear Sky IBL cubemap fetch completely.
            radiance = realtimeRoughSpecular.rgb;
        }
        else
        {
            float3 skyRadiance = VividSampleSkyIBL(directionWS, perceptualRoughness);
            float3 occludedEnvironment = lerp(realtimeRoughSpecular.rgb, skyRadiance, sharpSkyWeight);
            radiance = lerp(skyRadiance, occludedEnvironment, roughSpecCoverage);
        }
    }
    else
    {
        radiance = VividSampleSkyIBL(directionWS, perceptualRoughness);
    }
    float probeRemain = 1.0f - lumenFadeAlpha;
    float3 weightedProbeRadiance;
    float probeWeight;
    if (probeRemain > 0.0f && VividLightingLoop::TryEvaluateReflectionProbes(lightLoop, positionWS,
            normalWS, directionWS, perceptualRoughness, weightedProbeRadiance, probeWeight))
    {
        // Each lobe has its own direction-dependent hierarchy coverage. Probe
        // radiance is already weighted; only the remaining weight belongs to sky/rough env.
        float effectiveProbeWeight = saturate(probeWeight) * probeRemain;
        radiance = radiance * (1.0f - effectiveProbeWeight) + weightedProbeRadiance * probeRemain;
    }
    return radiance;
}

VividSimpleSlabIndirectLighting VividEvaluateSimpleSlabIndirectLighting(
    VividSurfaceSummaryData summary, VividSimpleSlabData slab,
    VividSimpleSlabPreLightData preLight, VividLightingLoopContext lightLoop,
    float3 positionWS, float3 viewDirectionWS, float4 realtimeDiffuseGI,
    float4 realtimeRoughSpecular = 0.0f, bool hasRealtimeRoughSpecular = false,
    float3 lumenSpecular = 0.0f, bool hasLumenSpecular = false)
{
    float3 diffuseIrradiance;
    if (realtimeDiffuseGI.a >= 1.0f)
        diffuseIrradiance = realtimeDiffuseGI.rgb;
    else if (VividHasDeferredExportFlag(summary.deferredExportHeader,
            VIVID_DEFERRED_EXPORT_FLAG_HAS_DIFFUSE_IRRADIANCE))
        diffuseIrradiance = summary.diffuseIrradiance;
    else if (VividHasProbeVolumeGI())
        diffuseIrradiance = SampleVividProbeVolume(positionWS,
            slab.normalWS, viewDirectionWS, 0xFFFFFFFFu, VividAllowUnoccludedSkyFallback());
    else
        diffuseIrradiance = VividAllowUnoccludedSkyFallback() ? VividSampleAmbientProbe(slab.normalWS) : 0.0;
    if (realtimeDiffuseGI.a > 0.0f && realtimeDiffuseGI.a < 1.0f)
        diffuseIrradiance = lerp(diffuseIrradiance, realtimeDiffuseGI.rgb, realtimeDiffuseGI.a);

    float3 singleScatterRadiance = VividSampleSimpleSlabEnvironment(
        lightLoop, positionWS, slab.normalWS, preLight.reflectionDirectionWS,
        slab.perceptualRoughness, realtimeRoughSpecular, realtimeDiffuseGI.a, hasRealtimeRoughSpecular,
        lumenSpecular, hasLumenSpecular);
    float3 multipleScatterRadiance = 0.0f;
    UNITY_BRANCH
    if (any(preLight.energy.multipleScatterSpecularAlbedo > 0.0f))
    {
        // V1 real-time broad-lobe approximation: sample the roughest existing
        // prefilter around N, independently of the GGX reflection direction.
        // This is NOT an exact convolution of the directional loss L(l).
        multipleScatterRadiance = VividSampleSimpleSlabEnvironment(
            lightLoop, positionWS, slab.normalWS, slab.normalWS, 1.0f,
            realtimeRoughSpecular, realtimeDiffuseGI.a, hasRealtimeRoughSpecular,
            0.0f, false);
    }

    float ao = saturate(summary.ambientOcclusion);
    VividSimpleSlabIndirectLighting lighting;
    lighting.diffuse = diffuseIrradiance * saturate(slab.diffuseAlbedo)
        * preLight.energy.diffuseTransmission * ao;
    lighting.singleScatterSpecular = singleScatterRadiance * preLight.energy.singleScatterSpecularAlbedo * ao;
    lighting.multipleScatterSpecular = multipleScatterRadiance * preLight.energy.multipleScatterSpecularAlbedo * ao;
    return lighting;
}

VividSimpleSlabDirectLighting VividEvaluateSimpleSlabAreaLight(
    VividSimpleSlabData slab, VividSimpleSlabPreLightData preLight,
    float3 positionWS, AreaLightData areaLight)
{
    VividSimpleSlabDirectLighting lighting = VividCreateEmptySimpleSlabDirectLighting();
    // Match the analytic direct kernel, using the unclamped view hemisphere.
    if (preLight.nDotV <= 0.0f || IsAreaLightBackfacing(areaLight, positionWS))
        return lighting;

    ApplyRectangularAreaLightBarnDoor(areaLight, positionWS);
    float intensity = EvaluateAreaLightIntensity(areaLight, positionWS);
    if (intensity <= 0.0f)
        return lighting;

    float3 center = mul(preLight.viewNormalBasis, areaLight.positionWS - positionWS);
    float3 right = mul(preLight.viewNormalBasis, areaLight.rightWS);
    float3 up = mul(preLight.viewNormalBasis, areaLight.upWS);
    bool isRectangle = areaLight.lightType == VIVID_AREA_LIGHT_TYPE_RECTANGLE;
    float diffuseIntegral;
    float specularIntegral;
    EvaluateLTC_AreaPair(
        isRectangle,
        center,
        right,
        up,
        areaLight.width * 0.5f,
        areaLight.height * 0.5f,
        transpose(preLight.ltcSpecular),
        true,
        true,
        diffuseIntegral,
        specularIntegral);
    float3 color = max(areaLight.color, 0.0f) * intensity;
    lighting.diffuse = diffuseIntegral * color
        * saturate(slab.diffuseAlbedo) * preLight.energy.diffuseTransmission;
    // Reuse the GGX fit ONLY for single scattering. The broad MS lobe uses the
    // normalized Lambert shape, preserving its white-furnace integral. This is
    // a shape approximation, not a fitted directional-loss LTC distribution.
    lighting.specular = color * (
        specularIntegral * preLight.energy.singleScatterSpecularAlbedo
        + diffuseIntegral * preLight.energy.multipleScatterSpecularAlbedo);
    return lighting;
}

VividSimpleSlabDeferredLighting VividComposeSimpleSlabDeferredLighting(
    VividSimpleSlabDirectLighting directLighting,
    VividSimpleSlabIndirectLighting indirectLighting,
    VividSimpleSlabEnergy energy)
{
    VividSimpleSlabDeferredLighting result;
    result.diffuseLighting = directLighting.diffuse + indirectLighting.diffuse;
    result.indirectSpecularLighting = indirectLighting.singleScatterSpecular + indirectLighting.multipleScatterSpecular;
    result.specularLighting = directLighting.specular + result.indirectSpecularLighting;
    result.indirectDiffuseLighting = indirectLighting.diffuse;
    result.screenSpaceReplaceableSpecularLighting = indirectLighting.singleScatterSpecular;
    result.screenSpaceReflectionFGD = energy.singleScatterSpecularAlbedo;
    // The pixel compositor owns emission. Neither albedo nor energy is applied again here.
    return result;
}

#endif
