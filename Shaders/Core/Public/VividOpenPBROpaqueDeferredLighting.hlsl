#ifndef VIVIDRP_OPENPBR_OPAQUE_DEFERRED_LIGHTING_INCLUDED
#define VIVIDRP_OPENPBR_OPAQUE_DEFERRED_LIGHTING_INCLUDED

#include "VividOpenPBROpaque.hlsl"
#include "VividOpenPBRV2.hlsl"
#include "VividOpenPBROpaqueGBuffer.hlsl"
#include "VividSimpleSlabDeferredLighting.hlsl"

// High-sample importance-sampling reference used by validation fixtures to
// verify the O(1) production directional albedo against Vendor OpenPBR.
OpenPBR_DiffuseSpecular VividIntegrateOpenPBROpaqueAlbedo(OpenPBR_PreparedBsdf prepared, uint sampleCount)
{
    OpenPBR_DiffuseSpecular albedo = openpbr_make_zero_diffuse_specular();
    [loop]
    for (uint i = 0u; i < sampleCount; ++i)
    {
        // Stratify the lobe selector; decorrelate the two directional dimensions.
        float3 random = float3((i + 0.5) / sampleCount,
            frac((i + 0.5) * 0.754877666), frac((i + 0.5) * 0.569840296));
        float3 direction;
        float pdf;
        OpenPBR_DiffuseSpecular weight;
        OpenPBR_BsdfLobeType sampledType;
        openpbr_sample(prepared, random, direction, weight, pdf, sampledType);
        // A rejected sample contributes zero; its other outputs are undefined.
        if (pdf > 0.0)
        {
            albedo.diffuse += weight.diffuse;
            albedo.specular += weight.specular;
        }
    }
    return openpbr_scale_diffuse_specular(albedo, 1.0 / sampleCount);
}

OpenPBR_DiffuseSpecular VividEvaluateOpenPBROpaqueLight(
    OpenPBR_PreparedBsdf prepared, float3 normalWS, float3 directionWS, float3 radiance)
{
    if (dot(normalWS, directionWS) <= 0.0)
        return openpbr_make_zero_diffuse_specular();
    // eval already contains NdotL and all vendor multiple scattering.
    return openpbr_scale_diffuse_specular(openpbr_eval(prepared, directionWS), radiance);
}

void VividAccumulateOpenPBROpaqueLight(OpenPBR_DiffuseSpecular light,
    inout VividSimpleSlabDeferredLighting result)
{
    result.diffuseLighting += light.diffuse;
    result.specularLighting += light.specular;
}

float3 VividEvaluateOpenPBROpaqueDiffuseBounce(VividOpenPBROpaqueInputs inputs,
    float3 directionWS, float3 incidentRadiance)
{
    // Screen traces and Surface Cache hits share a view-independent Lambertian
    // radiance contract. The visible surface still uses the complete OpenPBR BSDF.
    return saturate(VividOpenPBROpaqueDiffuseColor(inputs)) * max(incidentRadiance, 0.0)
        * (INV_PI * saturate(dot(inputs.normalWS, directionWS)));
}

VividSimpleSlabDeferredLighting VividEvaluateOpenPBROpaqueIndirect(
    VividOpenPBROpaqueInputs inputs, OpenPBR_DiffuseSpecular albedo,
    VividLightingLoopContext lightLoop, float3 positionWS, float3 viewDirectionWS, float ao,
    float4 realtimeDiffuseGI, bool realtimeOpenPbrDiffuse,
    float4 realtimeRoughSpecular = 0.0f, bool hasRealtimeRoughSpecular = false,
    float3 lumenSpecular = 0.0f, bool hasLumenSpecular = false)
{
    VividSimpleSlabDeferredLighting result = (VividSimpleSlabDeferredLighting)0;
    // Dense ReSTIR has already integrated the directional BRDF. Its filter
    // domain only factors out the receiver's base diffuse color.
    float3 diffuse = realtimeDiffuseGI.rgb;
    if (realtimeOpenPbrDiffuse)
        diffuse *= VividOpenPBROpaqueDiffuseColor(inputs);
    if (realtimeDiffuseGI.a < 1.0f)
    {
        bool allowAmbientFallback = VividAllowUnoccludedSkyFallback();
        float3 fallback = VividHasProbeVolumeGI()
            ? SampleVividProbeVolume(positionWS, inputs.normalWS, viewDirectionWS, 0xFFFFFFFFu, allowAmbientFallback)
            : (allowAmbientFallback ? VividSampleAmbientProbe(inputs.normalWS) : 0.0);
        diffuse = lerp(realtimeOpenPbrDiffuse ? fallback * albedo.diffuse : fallback,
            diffuse, realtimeDiffuseGI.a);
    }
    float3 reflection = GetSpecularDominantDir(inputs.normalWS,
        reflect(-viewDirectionWS, inputs.normalWS), inputs.specularRoughness,
        saturate(dot(inputs.normalWS, viewDirectionWS)));
    // Realtime split-sum approximation: existing GGX-prefiltered environment
    // times the complete OpenPBR directional albedo. No Slab FGD/MS is applied.
    float3 radiance = VividSampleSimpleSlabEnvironment(lightLoop, positionWS,
        inputs.normalWS, reflection, inputs.specularRoughness,
        realtimeRoughSpecular, realtimeDiffuseGI.a, hasRealtimeRoughSpecular,
        lumenSpecular, hasLumenSpecular);
    result.indirectDiffuseLighting = (realtimeOpenPbrDiffuse ? diffuse : diffuse * albedo.diffuse) * ao;
    result.indirectSpecularLighting = radiance * albedo.specular * ao;
    result.diffuseLighting = result.indirectDiffuseLighting;
    result.specularLighting = result.indirectSpecularLighting;
    // Native export v1 does not enable SSR. Keep replacement terms empty.
    return result;
}

struct VividOpenPBRAreaPreLight
{
    float nDotV;
    float3x3 viewNormalBasis;
    float3x3 ltcSpecularTranspose;
};

VividOpenPBRAreaPreLight VividPrepareOpenPBRAreaLight(
    float3 normalWS,
    float3 viewDirectionWS,
    float specularRoughness)
{
    VividOpenPBRAreaPreLight preLight = (VividOpenPBRAreaPreLight)0;
    float nDotV = dot(normalWS, viewDirectionWS);
    preLight.nDotV = nDotV;
    if (nDotV > 0.0f)
    {
        preLight.viewNormalBasis = GetOrthoBasisViewNormal(viewDirectionWS, normalWS, nDotV);
        preLight.ltcSpecularTranspose = transpose(SampleLtcMatrix(
            specularRoughness, saturate(nDotV), VIVID_LTC_LIGHTING_MODEL_GGX));
    }
    return preLight;
}

OpenPBR_DiffuseSpecular VividEvaluateOpenPBROpaqueAreaLight(
    VividOpenPBROpaqueInputs inputs,
    OpenPBR_DiffuseSpecular albedo,
    VividOpenPBRAreaPreLight preLight,
    float3 positionWS,
    AreaLightData light,
    out float3 diffuseBounce)
{
    diffuseBounce = 0.0f;
    if (preLight.nDotV <= 0.0f || IsAreaLightBackfacing(light, positionWS))
        return openpbr_make_zero_diffuse_specular();

    ApplyRectangularAreaLightBarnDoor(light, positionWS);
    float intensity = EvaluateAreaLightIntensity(light, positionWS);
    if (intensity <= 0.0f)
        return openpbr_make_zero_diffuse_specular();

    float3 center = mul(preLight.viewNormalBasis, light.positionWS - positionWS);
    float3 right = mul(preLight.viewNormalBasis, light.rightWS);
    float3 up = mul(preLight.viewNormalBasis, light.upWS);
    bool rectangle = light.lightType == VIVID_AREA_LIGHT_TYPE_RECTANGLE;
    bool evalDiffuse = any(albedo.diffuse > 0.0f);
    bool evalSpecular = any(albedo.specular > 0.0f);
    #if defined(VIVID_SSGI_SOURCE)
        evalDiffuse = true;
    #endif
    float diffuseIntegral;
    float specularIntegral;
    EvaluateLTC_AreaPair(
        rectangle,
        center,
        right,
        up,
        light.width * 0.5f,
        light.height * 0.5f,
        preLight.ltcSpecularTranspose,
        evalDiffuse,
        evalSpecular,
        diffuseIntegral,
        specularIntegral);

    float3 color = max(light.color, 0.0f) * intensity;
    #if defined(VIVID_SSGI_SOURCE)
        diffuseBounce = diffuseIntegral * color * saturate(VividOpenPBROpaqueDiffuseColor(inputs));
    #endif
    // Lambert/GGX LTC shapes with OpenPBR integrated amplitudes. This is a
    // shape approximation for EON and multiple scattering, not an OpenPBR fit.
    return openpbr_make_diffuse_specular(
        diffuseIntegral * color * albedo.diffuse,
        specularIntegral * color * albedo.specular);
}

OpenPBR_DiffuseSpecular VividEvaluateOpenPBROpaqueAreaLightRaw(
    VividOpenPBROpaqueInputs inputs,
    OpenPBR_DiffuseSpecular albedo,
    VividOpenPBRAreaPreLight preLight,
    float3 positionWS,
    VividLocalLightShadingGpuData rawLight,
    out float3 diffuseBounce)
{
    diffuseBounce = 0.0f;
    if (preLight.nDotV <= 0.0f)
        return openpbr_make_zero_diffuse_specular();

    uint kind = VividGetLocalLightKind(rawLight.typeAndFlags);
    bool isRectangle = kind != VIVID_LOCAL_LIGHT_KIND_TUBE;
    float3 lightPos = rawLight.positionWS;
    float3 unL = lightPos - positionWS;
    if (isRectangle && dot(unL, rawLight.directionWS) >= 0.0f)
        return openpbr_make_zero_diffuse_specular();

    float width = rawLight.shapeParams.x;
    float height = isRectangle ? rawLight.shapeParams.y : 0.0f;

    // Optional rectangular barn-door clipping (skipped immediately when disabled — common case).
    if (isRectangle && rawLight.shapeParams.z > 0.017f && rawLight.shapeParams.w > 0.05f)
    {
        AreaLightData barnLight = (AreaLightData)0;
        barnLight.lightType = VIVID_AREA_LIGHT_TYPE_RECTANGLE;
        barnLight.positionWS = lightPos;
        barnLight.rightWS = rawLight.rightWS;
        barnLight.upWS = rawLight.upWS;
        barnLight.forwardWS = rawLight.directionWS;
        barnLight.width = width;
        barnLight.height = height;
        barnLight.cosBarnDoorAngle = rawLight.shapeParams.z;
        barnLight.barnDoorLength = rawLight.shapeParams.w;
        ApplyRectangularAreaLightBarnDoor(barnLight, positionWS);
        lightPos = barnLight.positionWS;
        width = barnLight.width;
        height = barnLight.height;
        unL = lightPos - positionWS;
    }

    float halfW = width * 0.5f;
    float halfH = height * 0.5f;
    float intensity = PillowWindowing(
        unL,
        rawLight.rightWS,
        rawLight.upWS,
        halfW,
        halfH,
        rawLight.rangeAttenuationScale,
        rawLight.rangeAttenuationBias);
    if (intensity <= 0.0f)
        return openpbr_make_zero_diffuse_specular();

    float3 center = mul(preLight.viewNormalBasis, unL);
    float3 right = mul(preLight.viewNormalBasis, rawLight.rightWS);
    float3 up = mul(preLight.viewNormalBasis, rawLight.upWS);
    bool evalDiffuse = any(albedo.diffuse > 0.0f);
    bool evalSpecular = any(albedo.specular > 0.0f);
    #if defined(VIVID_SSGI_SOURCE)
        evalDiffuse = true;
    #endif
    float diffuseIntegral;
    float specularIntegral;
    EvaluateLTC_AreaPair(
        isRectangle,
        center,
        right,
        up,
        halfW,
        halfH,
        preLight.ltcSpecularTranspose,
        evalDiffuse,
        evalSpecular,
        diffuseIntegral,
        specularIntegral);

    float3 color = max(rawLight.color, 0.0f) * intensity;
    #if defined(VIVID_SSGI_SOURCE)
        diffuseBounce = diffuseIntegral * color * saturate(VividOpenPBROpaqueDiffuseColor(inputs));
    #endif
    return openpbr_make_diffuse_specular(
        diffuseIntegral * color * albedo.diffuse,
        specularIntegral * color * albedo.specular);
}

OpenPBR_DiffuseSpecular VividEvaluateOpenPBROpaqueAreaLight(
    VividOpenPBROpaqueInputs inputs, OpenPBR_DiffuseSpecular albedo,
    float3 positionWS, float3 viewDirectionWS, AreaLightData light, out float3 diffuseBounce)
{
    VividOpenPBRAreaPreLight preLight = VividPrepareOpenPBRAreaLight(
        inputs.normalWS, viewDirectionWS, inputs.specularRoughness);
    return VividEvaluateOpenPBROpaqueAreaLight(inputs, albedo, preLight, positionWS, light, diffuseBounce);
}

VividSimpleSlabDeferredLighting VividEvaluateOpenPBRV2Indirect(
    VividOpenPBRV2Inputs inputs,
    OpenPBR_ResolvedInputs resolved,
    VividOpenPBRV2AlbedoComponents comp,
    VividLightingLoopContext lightLoop,
    float3 positionWS,
    float3 viewDirectionWS,
    float ao,
    float4 realtimeDiffuseGI,
    bool realtimeOpenPbrDiffuse,
    float4 realtimeRoughSpecular = 0.0f,
    bool hasRealtimeRoughSpecular = false,
    float3 lumenSpecular = 0.0f,
    bool hasLumenSpecular = false)
{
    VividSimpleSlabDeferredLighting result = (VividSimpleSlabDeferredLighting)0;
    float3 baseNormal = resolved.geometry_basis.n;
    float3 coatNormal = resolved.geometry_coat_basis.n;

    // Diffuse GI
    float3 diffuse = realtimeDiffuseGI.rgb;
    if (realtimeOpenPbrDiffuse)
        diffuse *= VividOpenPBROpaqueDiffuseColor(inputs.core);
    if (realtimeDiffuseGI.a < 1.0f)
    {
        bool allowAmbientFallback = VividAllowUnoccludedSkyFallback();
        float3 fallback = VividHasProbeVolumeGI()
            ? SampleVividProbeVolume(positionWS, baseNormal, viewDirectionWS, 0xFFFFFFFFu, allowAmbientFallback)
            : (allowAmbientFallback ? VividSampleAmbientProbe(baseNormal) : 0.0f);
        diffuse = lerp(realtimeOpenPbrDiffuse ? fallback * comp.diffuse : fallback,
            diffuse, realtimeDiffuseGI.a);
    }

    // Base Specular IBL (with anisotropic bent normal when specular_anisotropy > 0)
    float3 bentBaseNormal = VividComputeAnisotropicBentNormal(
        resolved.geometry_basis,
        viewDirectionWS,
        resolved.specular_roughness_anisotropy,
        resolved.specular_anisotropy_rotation_cos_sin);
    float3 baseReflDir = GetSpecularDominantDir(
        bentBaseNormal,
        reflect(-viewDirectionWS, bentBaseNormal),
        comp.adjustedBaseRoughness,
        saturate(dot(bentBaseNormal, viewDirectionWS)));
    bool coatOwnsLumenSpecular = hasLumenSpecular && resolved.coat_weight >= 0.5f;
    float3 baseRadiance = VividSampleSimpleSlabEnvironment(
        lightLoop,
        positionWS,
        bentBaseNormal,
        baseReflDir,
        comp.adjustedBaseRoughness,
        realtimeRoughSpecular,
        realtimeDiffuseGI.a,
        hasRealtimeRoughSpecular,
        lumenSpecular,
        hasLumenSpecular && !coatOwnsLumenSpecular);
    float3 specIndirect = baseRadiance * comp.baseSpecular;

    // Independent Coat Specular IBL lobe
    if (resolved.coat_weight > 0.0f)
    {
        float3 coatReflDir = GetSpecularDominantDir(
            coatNormal,
            reflect(-viewDirectionWS, coatNormal),
            comp.adjustedCoatRoughness,
            saturate(dot(coatNormal, viewDirectionWS)));
        float3 coatRadiance = VividSampleSimpleSlabEnvironment(
            lightLoop,
            positionWS,
            coatNormal,
            coatReflDir,
            comp.adjustedCoatRoughness,
            realtimeRoughSpecular,
            realtimeDiffuseGI.a,
            hasRealtimeRoughSpecular,
            lumenSpecular,
            coatOwnsLumenSpecular);
        specIndirect += coatRadiance * comp.coatSpecular;
    }

    // Fuzz (Sheen) indirect lobe (broad grazing retro-reflection / rough environment)
    if (resolved.fuzz_weight > 0.0f)
    {
        float fuzzRough = max(resolved.fuzz_roughness, 0.5f);
        float3 fuzzRadiance = VividSampleSimpleSlabEnvironment(
            lightLoop,
            positionWS,
            baseNormal,
            baseNormal,
            fuzzRough,
            realtimeRoughSpecular,
            realtimeDiffuseGI.a,
            hasRealtimeRoughSpecular,
            0.0f,
            false);
        specIndirect += fuzzRadiance * comp.fuzzSpecular;
    }

    result.indirectDiffuseLighting = (realtimeOpenPbrDiffuse ? diffuse : diffuse * comp.diffuse) * ao;
    result.indirectSpecularLighting = specIndirect * ao;
    result.diffuseLighting = result.indirectDiffuseLighting;
    result.specularLighting = result.indirectSpecularLighting;
    return result;
}

struct VividOpenPBRV2AreaPreLight
{
    VividOpenPBRAreaPreLight base;
    VividOpenPBRAreaPreLight coat;
    bool hasCoat;
};

VividOpenPBRV2AreaPreLight VividPrepareOpenPBRV2AreaLight(
    OpenPBR_ResolvedInputs resolved,
    VividOpenPBRV2AlbedoComponents comp,
    float3 viewDirectionWS)
{
    VividOpenPBRV2AreaPreLight preLight = (VividOpenPBRV2AreaPreLight)0;
    preLight.base = VividPrepareOpenPBRAreaLight(
        resolved.geometry_basis.n, viewDirectionWS, comp.adjustedBaseRoughness);
    preLight.hasCoat = resolved.coat_weight > 0.0f;
    if (preLight.hasCoat)
    {
        preLight.coat = VividPrepareOpenPBRAreaLight(
            resolved.geometry_coat_basis.n, viewDirectionWS, comp.adjustedCoatRoughness);
    }
    return preLight;
}

OpenPBR_DiffuseSpecular VividEvaluateOpenPBRV2AreaLight(
    VividOpenPBRV2Inputs inputs,
    OpenPBR_ResolvedInputs resolved,
    VividOpenPBRV2AlbedoComponents comp,
    VividOpenPBRV2AreaPreLight preLight,
    float3 positionWS,
    AreaLightData light,
    out float3 diffuseBounce)
{
    diffuseBounce = 0.0f;
    bool evalBase = preLight.base.nDotV > 0.0f;
    bool evalCoat = preLight.hasCoat && preLight.coat.nDotV > 0.0f;
    if ((!evalBase && !evalCoat) || IsAreaLightBackfacing(light, positionWS))
        return openpbr_make_zero_diffuse_specular();

    ApplyRectangularAreaLightBarnDoor(light, positionWS);
    float intensity = EvaluateAreaLightIntensity(light, positionWS);
    if (intensity <= 0.0f)
        return openpbr_make_zero_diffuse_specular();

    float3 color = max(light.color, 0.0f) * intensity;
    bool rectangle = light.lightType == VIVID_AREA_LIGHT_TYPE_RECTANGLE;
    float halfW = light.width * 0.5f;
    float halfH = light.height * 0.5f;
    float3 diffOut = 0.0f;
    float3 specOut = 0.0f;

    if (evalBase)
    {
        float3 center = mul(preLight.base.viewNormalBasis, light.positionWS - positionWS);
        float3 right = mul(preLight.base.viewNormalBasis, light.rightWS);
        float3 up = mul(preLight.base.viewNormalBasis, light.upWS);
        bool needDiffuse = any(comp.diffuse > 0.0f) || resolved.fuzz_weight > 0.0f;
        bool needSpecular = any(comp.baseSpecular > 0.0f);
        #if defined(VIVID_SSGI_SOURCE)
            needDiffuse = true;
        #endif
        float diffuseIntegral;
        float specularIntegral;
        EvaluateLTC_AreaPair(
            rectangle,
            center,
            right,
            up,
            halfW,
            halfH,
            preLight.base.ltcSpecularTranspose,
            needDiffuse,
            needSpecular,
            diffuseIntegral,
            specularIntegral);
        #if defined(VIVID_SSGI_SOURCE)
            diffuseBounce = diffuseIntegral * color * saturate(VividOpenPBROpaqueDiffuseColor(inputs.core));
        #endif
        diffOut += diffuseIntegral * color * comp.diffuse;
        specOut += specularIntegral * color * comp.baseSpecular;
        if (resolved.fuzz_weight > 0.0f)
            specOut += diffuseIntegral * color * comp.fuzzSpecular;
    }

    if (evalCoat)
    {
        float3 coatCenter = mul(preLight.coat.viewNormalBasis, light.positionWS - positionWS);
        float3 coatRight = mul(preLight.coat.viewNormalBasis, light.rightWS);
        float3 coatUp = mul(preLight.coat.viewNormalBasis, light.upWS);
        float4 coatSpec = EvaluateLTC_Area(rectangle, coatCenter, coatRight, coatUp,
            halfW, halfH, preLight.coat.ltcSpecularTranspose);
        specOut += coatSpec.rgb * coatSpec.a * color * comp.coatSpecular;
    }

    return openpbr_make_diffuse_specular(diffOut, specOut);
}

OpenPBR_DiffuseSpecular VividEvaluateOpenPBRV2AreaLight(
    VividOpenPBRV2Inputs inputs,
    OpenPBR_ResolvedInputs resolved,
    VividOpenPBRV2AlbedoComponents comp,
    float3 positionWS,
    float3 viewDirectionWS,
    AreaLightData light,
    out float3 diffuseBounce)
{
    VividOpenPBRV2AreaPreLight preLight = VividPrepareOpenPBRV2AreaLight(resolved, comp, viewDirectionWS);
    return VividEvaluateOpenPBRV2AreaLight(inputs, resolved, comp, preLight, positionWS, light, diffuseBounce);
}

#endif
