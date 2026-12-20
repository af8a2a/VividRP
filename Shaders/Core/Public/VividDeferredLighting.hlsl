#ifndef VIVIDRP_DEFERRED_LIGHTING_INCLUDED
#define VIVIDRP_DEFERRED_LIGHTING_INCLUDED

#include "AutoExposure.hlsl"
#include "SurfaceSummaryGBuffer.hlsl"
#include "VividSubstrateBuffer.hlsl"
#include "VividHairFurBSDF.hlsl"
#include "VividSimpleSlabDirectLighting.hlsl"
#include "VividSimpleSlabDeferredLighting.hlsl"
#include "VividOpenPBROpaqueDeferredLighting.hlsl"
#include "VividEyeBSDF.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Shadow/VirtualShadowMap/VividVirtualShadowMapAddressing.hlsl"

#if defined(VIVID_DEFERRED_COMPUTE_WAVE_SCALARIZE) \
    && (defined(PLATFORM_SUPPORTS_WAVE_INTRINSICS) || defined(UNITY_COMPILER_DXC) || defined(UNITY_HW_SUPPORTS_WAVE))
#define VIVID_DEFERRED_WAVE_INTRINSICS 1
#endif

// Shared 2D Deferred input contract for compute and retained raster entrypoints.
// GBuffer contains TopLayer Surface Summary, never a legacy material ID.
// Substrate Closure Buffer stores authoritative OpenPBR/multi-closure payloads;
// LayerAux sidecar remains as legacy DualSlab/fallback storage.
Texture2D<float4> _GBuffer0;
Texture2D<float4> _GBuffer1;
Texture2D<float4> _GBuffer2;
Texture2D<float4> _GBuffer3;
Texture2D<float4> _DiffuseIrradiance;
Texture2D<float4> _LayerAux0;
Texture2D<float4> _LayerAux1;
Texture2DArray<uint> _SubstrateClosureBuffer;
Texture2D<float> _DepthTexture;
Texture2D<float> _DirectionalShadowTexture;
Texture2D<uint4> _VSMLocalShadowMaskBits;
StructuredBuffer<uint> _VSMPrunedLightOffsetCount;
StructuredBuffer<uint> _VSMPrunedLightIndices;
Texture2D<float> _GTAOTexture;
Texture2D<float4> _ScreenSpaceReflectionTexture;

uint _VSMLocalShadowMaskEnabled;
uint _ScreenSpaceReflectionEnabled;
uint _VividSlabLutReady;
uint _VividOpenPBRLutsReady;
uint _SubstrateClosureBufferEnabled;
uint _SubsurfaceSplitEnabled;
uint _VividEyeDebugMode;

#if defined(VIVID_REALTIME_DIFFUSE_GI)
#include "VividBentNormalPacking.hlsl"
Texture2D<float4> _RealtimeDiffuseGI;
Texture2D<float2> _RealtimeDiffuseGICoverage;
Texture2D<float4> _RealtimeBentNormal;
Texture2D<uint> _RealtimePackedBentNormal;
Texture2D<float4> _RealtimeRoughSpecular;
Texture2D<float3> _RealtimeLumenReflections;
uint _RealtimeBentNormalEnabled;
uint _RealtimeRoughSpecularEnabled;
uint _RealtimeLumenReflectionsEnabled;
uint _RealtimeDiffuseGIEnabled;
uint _RealtimeDiffuseGIOnly;
uint _RealtimeOpenPbrDiffuse;
#endif

bool VividHasRealtimeDiffuseGI()
{
#if defined(VIVID_REALTIME_DIFFUSE_GI)
    return _RealtimeDiffuseGIEnabled != 0u;
#else
    return false;
#endif
}

bool VividHasRealtimeRoughSpecular()
{
#if defined(VIVID_REALTIME_DIFFUSE_GI)
    return _RealtimeRoughSpecularEnabled != 0u;
#else
    return false;
#endif
}

bool VividHasRealtimeLumenReflections()
{
#if defined(VIVID_REALTIME_DIFFUSE_GI)
    return _RealtimeLumenReflectionsEnabled != 0u;
#else
    return false;
#endif
}

float4 LoadVividRealtimeRoughSpecular(uint2 pixelCoord)
{
#if defined(VIVID_REALTIME_DIFFUSE_GI)
    if (_RealtimeRoughSpecularEnabled != 0u)
    {
        float4 spec = _RealtimeRoughSpecular.Load(int3(pixelCoord, 0));
        if (_RealtimeRoughSpecularEnabled == 2u)
            spec.rgb *= VividGetOneOverPreExposure();
        return float4(max(spec.rgb, 0.0f), saturate(spec.a));
    }
#endif
    return 0.0f;
}

float3 LoadVividRealtimeLumenReflections(uint2 pixelCoord)
{
#if defined(VIVID_REALTIME_DIFFUSE_GI)
    if (_RealtimeLumenReflectionsEnabled != 0u)
    {
        float3 refl = _RealtimeLumenReflections.Load(int3(pixelCoord, 0));
        refl *= VividGetOneOverPreExposure();
        return max(isfinite(refl) ? refl : 0.0f, 0.0f);
    }
#endif
    return 0.0f;
}

float VividBentSpecularVisibility(uint2 pixelCoord, float3 normal, float3 view, float roughness)
{
#if defined(VIVID_REALTIME_DIFFUSE_GI)
    if (_RealtimeBentNormalEnabled == 2u)
    {
        // LumenScreenSpaceBentNormal.ush::CalculateSpecularOcclusion.
        float3 BentNormal = UnpackScreenBentNormal(_RealtimePackedBentNormal.Load(int3(pixelCoord, 0)));
        float AO = saturate(length(BentNormal));
        float ReflectionConeAngle = max(roughness, .1f) * PI;
        float UnoccludedAngle = AO * PI;
        float3 ReflectionVector = reflect(-view, normal);
        float AngleBetween = VividBentNormalAcosFast(clamp(dot(BentNormal, ReflectionVector) / max(AO, .001f), -1, 1));
        float AngleDifference = abs(ReflectionConeAngle - UnoccludedAngle);
        float SpecularOcclusion = smoothstep(0, 1.0, 1.0 - saturate(
            (AngleBetween - AngleDifference) / (ReflectionConeAngle + UnoccludedAngle - AngleDifference)));
        return lerp(0, SpecularOcclusion, saturate((UnoccludedAngle - .1f) / .2f));
    }
    if (_RealtimeBentNormalEnabled == 1u)
    {
        float4 history = _RealtimeBentNormal.Load(int3(pixelCoord, 0));
        float visibility = saturate(length(history.xyz));
        if (history.w > 0.0 && visibility < 0.999)
        {
            float openAngle = visibility * PI;
            float lobeAngle = max(roughness, 0.1) * PI;
            float separation = acos(clamp(dot(history.xyz, reflect(-view, normal)) / max(visibility, 0.001), -1.0, 1.0));
            float overlap = (openAngle + lobeAngle - separation) / max(2.0 * min(openAngle, lobeAngle), 1e-5);
            return smoothstep(0.0, 1.0, overlap) * saturate((openAngle - 0.1) / 0.2);
        }
    }
#endif
    return 1.0;
}

float4 LoadVividRealtimeDiffuseGI(uint2 pixelCoord, float3 diffuseAlbedo, bool isFoliage = false)
{
    #if defined(VIVID_REALTIME_DIFFUSE_GI)
        if (VividHasRealtimeDiffuseGI())
        {
            float4 gi;
            bool preMultipliedOnly = false;
            if (_RealtimeDiffuseGIEnabled >= 2u)
            {
                float3 coveredRgb = max(_RealtimeDiffuseGI.Load(int3(pixelCoord, 0)).rgb, 0.0f);
                if (_RealtimeDiffuseGIOnly != 0u)
                {
                    if (_RealtimeDiffuseGIEnabled == 3u)
                        coveredRgb *= VividGetOneOverPreExposure();
                    gi = float4(coveredRgb, 1.0f);
                    preMultipliedOnly = true;
                }
                else
                {
                    float packedCov = _RealtimeDiffuseGICoverage.Load(int3(pixelCoord, 0)).g;
                    if (_RealtimeDiffuseGIEnabled == 3u)
                        coveredRgb *= VividGetOneOverPreExposure();
                    float coverage = saturate((packedCov * 255.0f - 1.0f) * (1.0f / 254.0f));
                    float3 rgb = (coverage >= (253.5f / 254.0f))
                        ? coveredRgb
                        : (coverage > 1e-4f ? coveredRgb / coverage : 0.0f);
                    gi = float4(rgb, coverage);
                }
            }
            else
            {
                gi = _RealtimeDiffuseGI.Load(int3(pixelCoord, 0));
            }
            if (_RealtimeBentNormalEnabled == 2u)
            {
                float3 BentNormal = UnpackScreenBentNormal(_RealtimePackedBentNormal.Load(int3(pixelCoord, 0)));
                half AO = saturate(length(BentNormal));
                if (isFoliage)
                    AO = lerp(1.0h, AO, 0.7h); // UE 5 LumenScreenSpaceBentNormal.cpp FoliageOcclusionStrength = 0.7
                // DeferredShadingCommon.ush::AOMultiBounce with the Lumen albedo cap.
                half3 BaseColor = min(diffuseAlbedo, 0.5f);
                half3 a = 2.0404 * BaseColor - 0.3324;
                half3 b = -4.7951 * BaseColor + 0.6417;
                half3 c = 2.7552 * BaseColor + 0.6903;
                gi.rgb *= max(AO, ((AO * a + b) * AO + c) * AO);
            }
            // Compose the covered energy over black when fallback is suppressed.
            return (_RealtimeDiffuseGIOnly != 0u && !preMultipliedOnly) ? float4(gi.rgb * gi.a, 1.0) : gi;
        }
    #endif
    return 0.0;
}

VividSurfaceSummaryData LoadVividSurfaceSummary(uint2 pixelCoord)
{
    float4 rt0 = _GBuffer0.Load(int3(pixelCoord, 0));
    float4 rt1 = _GBuffer1.Load(int3(pixelCoord, 0));
    float4 rt2 = _GBuffer2.Load(int3(pixelCoord, 0));
    float4 rt3 = _GBuffer3.Load(int3(pixelCoord, 0));
    float4 rt4 = _DiffuseIrradiance.Load(int3(pixelCoord, 0));
    return VividUnpackSurfaceSummaryGBuffer(rt0, rt1, rt2, rt3, rt4);
}

bool TryLoadVividDualSlabLayerData(
    uint2 pixelCoord,
    out VividDualSlabLayerData layerData)
{
    float4 layerAux0 = _LayerAux0.Load(int3(pixelCoord, 0));
    float4 layerAux1 = _LayerAux1.Load(int3(pixelCoord, 0));
    layerData = VividUnpackDualSlabLayerSidecar(layerAux0, layerAux1);
    return VividIsDualSlabLayerSidecarValid(layerAux0);
}

VividSimpleSlabData BuildVividSimpleSlabData(
    VividSurfaceSummaryData summary)
{
    VividSimpleSlabData slab;
    slab.diffuseAlbedo = summary.diffuseAlbedo;
    slab.specularF0 = summary.specularF0;
    slab.perceptualRoughness = summary.perceptualRoughness;
    slab.normalWS = summary.normalWS;
    return slab;
}

float SampleDirectionalShadow(uint2 pixelCoord)
{
    float2 uv = (float2(pixelCoord) + 0.5) * _ScreenSize.zw;
    return _DirectionalShadowTexture.SampleLevel(sampler_PointClamp, uv, 0).x;
}

float SampleGTAO(uint2 pixelCoord)
{
    if (VividHasRealtimeDiffuseGI())
        return 1.0;

    float2 uv = (float2(pixelCoord) + 0.5) * _ScreenSize.zw;
    return _GTAOTexture.SampleLevel(sampler_PointClamp, uv, 0).x;
}

float4 LoadScreenSpaceReflection(
    uint2 pixelCoord,
    VividSurfaceSummaryData summary)
{
    if (_ScreenSpaceReflectionEnabled == 0u || VividHasRealtimeDiffuseGI())
        return float4(0.0, 0.0, 0.0, 0.0);

    if (!VividHasDeferredExportFlag(
            summary.deferredExportHeader,
            VIVID_DEFERRED_EXPORT_FLAG_RECEIVE_SSR))
        return float4(0.0, 0.0, 0.0, 0.0);

    float4 reflection = _ScreenSpaceReflectionTexture.Load(int3(pixelCoord, 0));
    return float4(VividApplyPreExposure(max(reflection.rgb, 0.0)), saturate(reflection.a));
}

float EvaluateDeferredDirectionalShadowAttenuation(
    uint2 pixelCoord,
    uint lightIndex,
    DirectionalLightData directionalLight)
{
    if ((int)lightIndex != _MainDirectionalLightIndex)
        return 1.0;

    float directionalShadow = saturate(SampleDirectionalShadow(pixelCoord));
    return lerp(1.0, directionalShadow, saturate(directionalLight.shadowStrength));
}

struct VividDeferredLocalShadowContext
{
    bool active;
    uint4 maskBits;
    uint prunedOffset;
    uint prunedCount;
    uint rawPrunedCount;
    uint areaPrunedOffset;
    uint areaPrunedCount;
};

VividDeferredLocalShadowContext CreateDeferredLocalShadowContext(
    uint2 pixelCoord,
    uint2 tileCoord,
    uint sliceIndex)
{
    VividDeferredLocalShadowContext ctx = (VividDeferredLocalShadowContext)0;
    if (_VSMLocalShadowMaskEnabled == 0u
        || (_ClusteredPunctualLightGridEnabled == 0u && _ClusteredAreaLightGridEnabled == 0u))
        return ctx;

    uint punctualCount = 0u;
    uint rawPunctualCount = 0u;
    uint punctualOffset = 0u;
    if (_ClusteredPunctualLightGridEnabled != 0u)
    {
        uint clusterIndex = VividClusteredLighting::GetLayeredOffsetBufferIndex(
            LIGHTCATEGORY_PUNCTUAL, tileCoord, sliceIndex);
        uint packed = _VSMPrunedLightOffsetCount[clusterIndex];
        punctualOffset = packed & LIGHT_CLUSTER_PACKING_OFFSET_MASK;
        rawPunctualCount = (packed >> LIGHT_CLUSTER_PACKING_OFFSET_BITS) & LIGHT_CLUSTER_PACKING_COUNT_MASK;
        punctualCount = min(rawPunctualCount, VIVID_VSM_MAX_PACKED_LOCAL_LIGHTS);
    }

    uint areaCount = 0u;
    uint areaOffset = 0u;
    if (_ClusteredAreaLightGridEnabled != 0u && _AreaLightCount > 0u
        && punctualCount < VIVID_VSM_MAX_PACKED_LOCAL_LIGHTS)
    {
        uint areaClusterIndex = VividClusteredLighting::GetLayeredOffsetBufferIndex(
            LIGHTCATEGORY_AREA, tileCoord, sliceIndex);
        uint areaPacked = _VSMPrunedLightOffsetCount[areaClusterIndex];
        areaOffset = areaPacked & LIGHT_CLUSTER_PACKING_OFFSET_MASK;
        areaCount = min(
            (areaPacked >> LIGHT_CLUSTER_PACKING_OFFSET_BITS) & LIGHT_CLUSTER_PACKING_COUNT_MASK,
            VIVID_VSM_MAX_PACKED_LOCAL_LIGHTS - punctualCount);
    }

    if (punctualCount == 0u && areaCount == 0u)
        return ctx;

    ctx.active = true;
    ctx.maskBits = _VSMLocalShadowMaskBits.Load(int3(pixelCoord, 0));
    ctx.prunedOffset = punctualOffset;
    ctx.prunedCount = punctualCount;
    ctx.rawPrunedCount = rawPunctualCount;
    ctx.areaPrunedOffset = areaOffset;
    ctx.areaPrunedCount = areaCount;
    return ctx;
}

VividDeferredLocalShadowContext CreateDeferredLocalShadowContext(
    uint2 pixelCoord,
    VividLightCluster cluster)
{
    if (!cluster.HasShadowedLocalLights())
        return (VividDeferredLocalShadowContext)0;
    return CreateDeferredLocalShadowContext(pixelCoord, cluster.tileCoord, cluster.sliceIndex);
}

VividDeferredLocalShadowContext CreateDeferredLocalShadowContext(
    uint2 pixelCoord,
    float3 positionWS)
{
    uint2 tileCoord = VividClusteredLighting::GetTileCoord(pixelCoord);
    float viewDepth = VividClusteredLighting::GetViewDepthWS(positionWS);
    uint sliceIndex = VividClusteredLighting::GetSliceIndex(pixelCoord, viewDepth);
    return CreateDeferredLocalShadowContext(pixelCoord, tileCoord, sliceIndex);
}

bool CanUseDirectPrunedLocalShadowSlots(
    bool shadowActive,
    uint prunedOffset,
    uint prunedCount,
    uint rawPrunedCount,
    uint shadowedOffset,
    uint shadowedCount)
{
    // VSMPruneLightGridCS retains a subset of [shadowedOffset .. shadowedOffset + shadowedCount)
    // with each shadowed light emitted at most once. When rawPrunedCount == shadowedCount <= 32
    // and offsets match, _VSMPrunedLightIndices[prunedOffset + slot] is a 1:1 bijection with
    // the shadowed bucket and bit-slot `slot` directly maps to maskBits without any search.
    return shadowActive
        && shadowedCount > 0u
        && prunedOffset == shadowedOffset
        && rawPrunedCount == shadowedCount
        && prunedCount == shadowedCount;
}

float EvaluateDeferredLocalShadowAttenuationIndexed(
    bool shadowActive,
    uint4 maskBits,
    uint prunedOffset,
    uint prunedCount,
    bool directPruned,
    uint directSlot,
    uint punctualLightIndex,
    float shadowStrength)
{
    if (!shadowActive || prunedCount == 0u || shadowStrength <= 0.0f)
        return 1.0f;

    if (directPruned)
    {
        float shadow = VividVSMUnpackShadowMask4Bit(maskBits, directSlot);
        return lerp(1.0f, shadow, saturate(shadowStrength));
    }

    [loop]
    for (uint slot = 0u; slot < prunedCount; ++slot)
    {
        if (_VSMPrunedLightIndices[prunedOffset + slot] == punctualLightIndex)
        {
            float shadow = VividVSMUnpackShadowMask4Bit(maskBits, slot);
            return lerp(1.0f, shadow, saturate(shadowStrength));
        }
    }

    return 1.0f;
}

float EvaluateDeferredLocalShadowAttenuation(
    VividDeferredLocalShadowContext ctx,
    uint punctualLightIndex,
    PunctualLightData light)
{
    return EvaluateDeferredLocalShadowAttenuationIndexed(
        ctx.active,
        ctx.maskBits,
        ctx.prunedOffset,
        ctx.prunedCount,
        false,
        0u,
        punctualLightIndex,
        light.shadowStrength);
}

void EvaluateDeferredOpenPBRRawPunctualLight(
    VividOpenPBROpaqueInputs inputs,
    OpenPBR_PreparedBsdf prepared,
    float3 positionWS,
    float3 unitNormalWS,
    VividLocalLightShadingGpuData rawLight,
    uint punctualLightIndex,
    bool isShadowed,
    bool shadowActive,
    uint4 shadowMaskBits,
    uint prunedOffset,
    uint prunedCount,
    bool directPruned,
    uint directSlot,
    inout VividSimpleSlabDeferredLighting result,
    inout float3 diffuseBounce)
{
    uint kind = VividGetLocalLightKind(rawLight.typeAndFlags);
    float3 direction;
    float atten;
    if (kind != VIVID_LOCAL_LIGHT_KIND_BOX)
    {
        float3 unL = rawLight.positionWS - positionWS;
        float distSq = dot(unL, unL);
        float NdotUnL = dot(unitNormalWS, unL);
        float winArg = distSq * rawLight.rangeAttenuationScale;
        float win = saturate(rawLight.rangeAttenuationBias - winArg * winArg);
        if (NdotUnL <= 0.0f || distSq <= VIVID_SIMPLE_SLAB_MIN_PUNCTUAL_DISTANCE_SQ || win <= 0.0f)
            return;

        float invDist = rsqrt(distSq);
        direction = unL * invDist;
        float shapeRadiusSq = rawLight.shapeParams.y;
        float attenInvDist = shapeRadiusSq > 0.0f ? rsqrt(distSq + shapeRadiusSq) : invDist;
        atten = min(attenInvDist, 1.0f / PUNCTUAL_LIGHT_THRESHOLD) * win;
        if (kind == VIVID_LOCAL_LIGHT_KIND_SPOT)
        {
            float spotCos = dot(-direction, rawLight.directionWS);
            atten *= AngleAttenuation(spotCos, rawLight.shapeParams.z, rawLight.shapeParams.w);
        }
        atten *= atten;
        if (atten <= 0.0f)
            return;
    }
    else
    {
        direction = -rawLight.directionWS;
        if (dot(unitNormalWS, direction) <= 0.0f)
            return;
        float3 lightToSample = positionWS - rawLight.positionWS;
        float z = dot(lightToSample, rawLight.directionWS);
        float distSq = z * z;
        if (distSq <= VIVID_SIMPLE_SLAB_MIN_PUNCTUAL_DISTANCE_SQ)
            return;
        float x = dot(lightToSample, rawLight.rightWS * rawLight.shapeParams.z);
        float y = dot(lightToSample, rawLight.upWS * rawLight.shapeParams.w);
        float boundsDist = max(max(abs(x), abs(y)), abs(z - 0.5f * rawLight.range) - 0.5f * rawLight.range + 1.0f);
        if (boundsDist > 1.0f)
            return;
        float winArg = distSq * rawLight.rangeAttenuationScale;
        float win = saturate(rawLight.rangeAttenuationBias - winArg * winArg);
        atten = win * win;
        if (atten <= 0.0f)
            return;
    }

    if (isShadowed)
    {
        atten *= EvaluateDeferredLocalShadowAttenuationIndexed(
            shadowActive,
            shadowMaskBits,
            prunedOffset,
            prunedCount,
            directPruned,
            directSlot,
            punctualLightIndex,
            rawLight.shadowStrength);
        if (atten <= 0.0f)
            return;
    }

    float3 radiance = max(rawLight.color, 0.0f) * atten;
    #if defined(VIVID_SSGI_SOURCE)
        diffuseBounce += VividEvaluateOpenPBROpaqueDiffuseBounce(inputs, direction, radiance);
    #endif
    VividAccumulateOpenPBROpaqueLight(
        openpbr_scale_diffuse_specular(openpbr_eval(prepared, direction), radiance), result);
}

void EvaluateDeferredOpenPBRClusterPunctuals(
    VividOpenPBROpaqueInputs inputs,
    OpenPBR_PreparedBsdf prepared,
    float3 positionWS,
    float3 unitNormalWS,
    uint shadowedOffset,
    uint shadowedCount,
    uint unshadowedOffset,
    uint unshadowedCount,
    bool shadowActive,
    uint4 shadowMaskBits,
    uint prunedOffset,
    uint prunedCount,
    uint rawPrunedCount,
    inout VividSimpleSlabDeferredLighting result,
    inout float3 diffuseBounce)
{
    bool directPruned = CanUseDirectPrunedLocalShadowSlots(
        shadowActive, prunedOffset, prunedCount, rawPrunedCount, shadowedOffset, shadowedCount);

    [loop]
    for (uint s = 0u; s < shadowedCount; ++s)
    {
        uint lightSlot = directPruned
            ? _VSMPrunedLightIndices[prunedOffset + s]
            : _CulledLightDataGrid[shadowedOffset + s];
        #if defined(VIVID_DEFERRED_WAVE_INTRINSICS)
            lightSlot = WaveReadLaneFirst(lightSlot);
        #endif
        if (_VividLocalLightTotalCapacity != 0u && lightSlot >= _VividLocalLightTotalCapacity)
            continue;
        VividLocalLightShadingGpuData rawLight = _VividLocalLightShadingData[lightSlot];
        EvaluateDeferredOpenPBRRawPunctualLight(
            inputs, prepared, positionWS, unitNormalWS, rawLight, lightSlot,
            true, shadowActive, shadowMaskBits, prunedOffset, prunedCount, directPruned, s,
            result, diffuseBounce);
    }

    [loop]
    for (uint u = 0u; u < unshadowedCount; ++u)
    {
        uint lightSlot = _CulledLightDataGrid[unshadowedOffset + u];
        #if defined(VIVID_DEFERRED_WAVE_INTRINSICS)
            lightSlot = WaveReadLaneFirst(lightSlot);
        #endif
        if (_VividLocalLightTotalCapacity != 0u && lightSlot >= _VividLocalLightTotalCapacity)
            continue;
        VividLocalLightShadingGpuData rawLight = _VividLocalLightShadingData[lightSlot];
        EvaluateDeferredOpenPBRRawPunctualLight(
            inputs, prepared, positionWS, unitNormalWS, rawLight, lightSlot,
            false, false, 0u, 0u, 0u, false, 0u,
            result, diffuseBounce);
    }
}

float EvaluateDeferredAreaShadowAttenuation(
    VividDeferredLocalShadowContext ctx,
    uint areaLightIndex)
{
    if (!ctx.active || ctx.areaPrunedCount == 0u)
        return 1.0;

    [loop]
    for (uint a = 0u; a < ctx.areaPrunedCount; ++a)
    {
        if (_VSMPrunedLightIndices[ctx.areaPrunedOffset + a] == areaLightIndex)
        {
            // AreaLight shadowStrength is pre-applied during VSMResolveLocalShadows packing.
            return VividVSMUnpackShadowMask4Bit(ctx.maskBits, ctx.prunedCount + a);
        }
    }

    return 1.0;
}

// Opaque deferred shading-normal horizon clamp (Frostbite / HDRP / UE5 GetShiftedNormal):
// Perturbed normal-map ridges on visible front-facing opaque triangles can dip behind
// viewDirectionWS at grazing angles. Minimally project N onto the view hemisphere so
// direct/indirect OpenPBR lighting never drops to (0,0,0) black or flickers across dot(N,V)==0.
float3 VividClampOpaqueDeferredNormalToView(float3 normalWS, float3 viewDirectionWS)
{
    const float kMinNdotV = 1e-2f;
    float nDotV = dot(normalWS, viewDirectionWS);
    if (nDotV < kMinNdotV)
        normalWS = SafeNormalize(normalWS + viewDirectionWS * (kMinNdotV - nDotV));
    return normalWS;
}

void VividClampOpaqueDeferredBasisToView(inout OpenPBR_Basis basis, float3 viewDirectionWS)
{
    const float kMinNdotV = 1e-2f;
    float nDotV = dot(basis.n, viewDirectionWS);
    if (nDotV < kMinNdotV)
    {
        float3 shiftedN = SafeNormalize(basis.n + viewDirectionWS * (kMinNdotV - nDotV));
        float handedness = dot(cross(basis.n, basis.t), basis.b) < 0.0f ? -1.0f : 1.0f;
        basis = VividMakeOpenPBRBasisFromTangent(shiftedN, basis.t, handedness);
    }
}

bool TryEvaluateDeferredOpenPBROpaqueLighting(VividSurfaceSummaryData summary,
    uint2 pixelCoord, float3 positionWS, out VividSimpleSlabDeferredLighting result,
    out float3 diffuseBounce)
{
    result = (VividSimpleSlabDeferredLighting)0;
    diffuseBounce = 0.0;
    if (_VividOpenPBRLutsReady == 0u)
        return false;

    VividOpenPBROpaqueInputs inputs;
    bool loadedInputs = false;
    if (_SubstrateClosureBufferEnabled != 0u)
    {
        loadedInputs = VividTryLoadSubstrateOpenPBROpaqueSingle(
            _SubstrateClosureBuffer,
            pixelCoord,
            inputs);
    }
    if (!loadedInputs)
    {
        uint width, height, auxWidth, auxHeight, aux1Width, aux1Height;
        _GBuffer0.GetDimensions(width, height);
        _LayerAux0.GetDimensions(auxWidth, auxHeight);
        _LayerAux1.GetDimensions(aux1Width, aux1Height);
        if (width != auxWidth || height != auxHeight
            || width != aux1Width || height != aux1Height)
            return false;
        loadedInputs = VividTryUnpackOpenPBROpaqueGBuffer(
            summary,
            _DiffuseIrradiance.Load(int3(pixelCoord, 0)),
            _LayerAux0.Load(int3(pixelCoord, 0)),
            _LayerAux1.Load(int3(pixelCoord, 0)),
            inputs);
    }
    if (!loadedInputs)
        return false;
    if (VividValidateOpenPBROpaqueInputs(inputs, 0u) != 0u)
        return false;
    float3 viewDirectionWS = SafeNormalize(GetWorldSpaceCameraViewDir(positionWS));
    float3 unitNormalWS = VividClampOpaqueDeferredNormalToView(normalize(inputs.normalWS), viewDirectionWS);
    inputs.normalWS = unitNormalWS;

    // Split live ranges into 3 non-overlapping phases (Indirect -> Directional/Punctual -> Area)
    // so OpenPBR_ResolvedInputs and OpenPBR_PreparedBsdf never stay live across IBL/Lumen or LTC loops.
    OpenPBR_DiffuseSpecular albedo = VividEvaluateOpenPBROpaqueAlbedo(
        inputs, unitNormalWS, viewDirectionWS);
    VividLightCluster cluster = VividLight::Cluster(pixelCoord, positionWS);
    VividLightingLoopContext lightLoop = VividLightingLoop::CreateFromCluster(cluster);
    bool realtimeOpenPbrDiffuse = false;
    #if defined(VIVID_REALTIME_DIFFUSE_GI)
        realtimeOpenPbrDiffuse = _RealtimeOpenPbrDiffuse != 0u;
    #endif
    result = VividEvaluateOpenPBROpaqueIndirect(inputs, albedo, lightLoop,
        positionWS, viewDirectionWS, saturate(summary.ambientOcclusion),
        LoadVividRealtimeDiffuseGI(pixelCoord, summary.diffuseAlbedo), realtimeOpenPbrDiffuse,
        LoadVividRealtimeRoughSpecular(pixelCoord), VividHasRealtimeRoughSpecular(),
        LoadVividRealtimeLumenReflections(pixelCoord), VividHasRealtimeLumenReflections());

    VividDeferredLocalShadowContext localShadowCtx = (VividDeferredLocalShadowContext)0;
    VividDirectionalLightRange dirLights = VividLight::Directionals();
    VividLocalLightRange punctuals = (VividLocalLightRange)0;
    if (_PunctualLightCount > 0u)
        punctuals = cluster.Punctuals();
    if (punctuals.HasAny() || _AreaLightCount > 0u)
        localShadowCtx = CreateDeferredLocalShadowContext(pixelCoord, cluster);
    if (dirLights.HasAny() || punctuals.HasAny())
    {
        OpenPBR_ResolvedInputs resolved;
        VividTryResolveOpenPBROpaqueInputs(inputs, 0u, resolved);
        OpenPBR_PreparedBsdf prepared = VividPrepareOpenPBROpaque(resolved, viewDirectionWS);

        DirectionalLightData dirLight;
        uint dirIndex;
        [loop]
        while (dirLights.Next(dirLight, dirIndex))
        {
            float3 dirL = SafeNormalize(dirLight.directionWS);
            if (dot(unitNormalWS, dirL) <= 0.0f)
                continue;
            float shadow = EvaluateDeferredDirectionalShadowAttenuation(pixelCoord, dirIndex, dirLight);
            if (shadow <= 0.0f)
                continue;
            float3 radiance = max(dirLight.color, 0.0f) * shadow;
            #if defined(VIVID_SSGI_SOURCE)
                diffuseBounce += VividEvaluateOpenPBROpaqueDiffuseBounce(inputs, dirL, radiance);
            #endif
            VividAccumulateOpenPBROpaqueLight(
                openpbr_scale_diffuse_specular(openpbr_eval(prepared, dirL), radiance), result);
        }

        if (punctuals.HasAny())
        {
            #if defined(VIVID_DEFERRED_WAVE_INTRINSICS)
            [loop]
            for (;;)
            {
                uint scalarCluster = WaveReadLaneFirst(cluster.flatCellIndex);
                if (cluster.flatCellIndex == scalarCluster)
                {
                    EvaluateDeferredOpenPBRClusterPunctuals(
                        inputs, prepared, positionWS, unitNormalWS,
                        WaveReadLaneFirst(punctuals.shadowedOffset),
                        WaveReadLaneFirst(punctuals.shadowedCount),
                        WaveReadLaneFirst(punctuals.unshadowedOffset),
                        WaveReadLaneFirst(punctuals.unshadowedCount),
                        WaveReadLaneFirst(localShadowCtx.active ? 1u : 0u) != 0u,
                        localShadowCtx.maskBits,
                        WaveReadLaneFirst(localShadowCtx.prunedOffset),
                        WaveReadLaneFirst(localShadowCtx.prunedCount),
                        WaveReadLaneFirst(localShadowCtx.rawPrunedCount),
                        result, diffuseBounce);
                    break;
                }
            }
            #else
            EvaluateDeferredOpenPBRClusterPunctuals(
                inputs, prepared, positionWS, unitNormalWS,
                punctuals.shadowedOffset,
                punctuals.shadowedCount,
                punctuals.unshadowedOffset,
                punctuals.unshadowedCount,
                localShadowCtx.active,
                localShadowCtx.maskBits,
                localShadowCtx.prunedOffset,
                localShadowCtx.prunedCount,
                localShadowCtx.rawPrunedCount,
                result, diffuseBounce);
            #endif
        }
    }
    [branch]
    if (_AreaLightCount > 0u)
    {
        VividLocalLightRange areas = cluster.Areas();
        if (areas.HasAny())
        {
            VividOpenPBRAreaPreLight areaPreLight = VividPrepareOpenPBRAreaLight(
                unitNormalWS, viewDirectionWS, inputs.specularRoughness);
            VividLocalLightShadingGpuData rawArea;
            uint areaLightIndex;
            bool areaIsShadowed;
            [loop]
            while (areas.NextRaw(rawArea, areaLightIndex, areaIsShadowed))
            {
                float areaShadow = areaIsShadowed ? EvaluateDeferredAreaShadowAttenuation(localShadowCtx, areaLightIndex) : 1.0f;
                if (areaShadow > 0.0f)
                {
                    float3 areaBounce;
                    OpenPBR_DiffuseSpecular contrib = VividEvaluateOpenPBROpaqueAreaLightRaw(
                        inputs, albedo, areaPreLight, positionWS, rawArea, areaBounce);
                    contrib.diffuse *= areaShadow;
                    contrib.specular *= areaShadow;
                    VividAccumulateOpenPBROpaqueLight(contrib, result);
                    #if defined(VIVID_SSGI_SOURCE)
                        diffuseBounce += areaBounce * areaShadow;
                    #endif
                }
            }
        }
    }
    return true;
}

// Thin-walled backlit transmission & terminator wrap approximation for fur/fuzz slabs
// using the frozen Substrate header flag VIVID_SUBSTRATE_FLAG_THIN_WALLED (no ABI expansion).
float3 EvaluateVividThinWalledTransmission(
    VividOpenPBRV2Inputs v2Inputs,
    float3 baseNormal,
    float3 viewDirectionWS,
    float3 lightDir,
    float3 lightColor,
    float shadow,
    float ambientOcclusion)
{
    float ao = saturate(ambientOcclusion);
    float tipTransmittance = saturate(v2Inputs.fuzzWeight) * ao * ao;
    if (tipTransmittance <= 1e-4f)
        return 0.0f.xxx;

    float3 transColor = saturate(lerp(v2Inputs.core.baseColor, v2Inputs.fuzzColor, 0.45f));
    float3 backHalf = SafeNormalize(lightDir + baseNormal * 0.35f);
    float vDotBackL = saturate(dot(viewDirectionWS, -backHalf));
    float ttLobe = pow(vDotBackL, 3.0f) * 0.85f + pow(vDotBackL, 12.0f) * 0.75f;

    float NdotL = dot(baseNormal, lightDir);
    float wrapNdotL = saturate((NdotL + 0.55f) / 1.55f);
    float backWrap = max(wrapNdotL - max(NdotL, 0.0f), 0.0f);

    // Unshadowed outer fur tips get full backlit transmission; self-shadowed coat tips retain
    // subtle warm multiple-scattering penetration modulated by ao^2 so dense roots stay dark.
    float shadowTransmission = lerp(0.16f, 1.0f, saturate(shadow));
    float3 transRadiance = max(lightColor, 0.0f) * shadowTransmission * INV_PI;
    return transRadiance * transColor * tipTransmittance * (backWrap * 0.65f + ttLobe * 0.55f);
}

// Verbatim port of UE 5 ShadingModels.ush TwoSidedBxDF() / SubstrateEvaluation.ush SSS_TYPE_TWO_SIDED_WRAP.
// Routed via frozen Substrate ABI v1 combination: VIVID_SUBSTRATE_FLAG_THIN_WALLED + VIVID_SUBSTRATE_FEATURE_SUBSURFACE.
float3 EvaluateVividTwoSidedFoliageTransmission(
    VividOpenPBRV2Inputs v2Inputs,
    float3 baseNormal,
    float3 viewDirectionWS,
    float3 lightDir,
    float3 lightColor,
    float shadow,
    float ambientOcclusion)
{
    float3 subsurfaceColor = saturate(v2Inputs.subsurfaceColor) * saturate(v2Inputs.subsurfaceWeight);
    if (!any(subsurfaceColor > 1e-4f))
        return 0.0f.xxx;

    // http://blog.stevemcauley.com/2011/12/03/energy-conserving-wrapped-diffuse/
    const float wrap = 0.5f;
    const float wrapNoL = saturate((-dot(baseNormal, lightDir) + wrap) / ((1.0f + wrap) * (1.0f + wrap)));

    // UE 5 BRDF.ush D_GGX(0.6 * 0.6, saturate(-VoL))
    const float voL = dot(viewDirectionWS, lightDir);
    const float negVoL = saturate(-voL);
    const float a2 = 0.6f * 0.6f;
    const float d = (negVoL * a2 - negVoL) * negVoL + 1.0f;
    const float scatter = a2 / (PI * d * d);

    // Unshadowed leaves get full backlit transmission; self-shadowed foliage margins retain
    // only subtle multiple-scattering penetration so deep shadowed interiors stay grounded.
    const float shadowFloor = saturate(v2Inputs.subsurfaceTransmissionScale) * 0.035f * saturate(ambientOcclusion);
    const float shadowTransmission = lerp(shadowFloor, 1.0f, saturate(shadow));
    return max(lightColor, 0.0f) * (shadowTransmission * wrapNoL * scatter) * subsurfaceColor;
}

void EvaluateDeferredOpenPBRV2SinglePunctualLight(
    VividOpenPBRV2Inputs v2Inputs,
    OpenPBR_ResolvedInputs resolved,
    OpenPBR_PreparedBsdf prepared,
    float3 positionWS,
    float3 baseNormal,
    float3 coatNormal,
    float3 viewDirectionWS,
    float surfaceAO,
    bool twoSidedFoliage,
    bool thinWalledTransmissive,
    PunctualLightData light,
    uint punctualLightIndex,
    bool isShadowed,
    bool shadowActive,
    uint4 shadowMaskBits,
    uint prunedOffset,
    uint prunedCount,
    bool directPruned,
    uint directSlot,
    inout VividSimpleSlabDeferredLighting result,
    inout float3 diffuseBounce)
{
    float3 direction;
    float4 distances;
    GetVividPunctualLightVectors(positionWS, light, direction, distances);
    if (distances.y <= VIVID_SIMPLE_SLAB_MIN_PUNCTUAL_DISTANCE_SQ)
        return;
    bool frontLit = dot(baseNormal, direction) > 0.0f
        || (resolved.coat_weight > 0.0f && dot(coatNormal, direction) > 0.0f);
    if (!frontLit && !twoSidedFoliage && !thinWalledTransmissive)
        return;
    float attenuation = VividPunctualLightAttenuationWithDistanceModification(
        light, positionWS - light.positionWS, distances);
    if (attenuation > 0.0f)
    {
        float localShadow = isShadowed
            ? EvaluateDeferredLocalShadowAttenuationIndexed(
                shadowActive, shadowMaskBits, prunedOffset, prunedCount,
                directPruned, directSlot, punctualLightIndex, light.shadowStrength)
            : 1.0f;
        if (localShadow > 0.0f && frontLit)
        {
            float3 radiance = max(light.color, 0.0f) * (attenuation * localShadow);
            #if defined(VIVID_SSGI_SOURCE)
                diffuseBounce += VividEvaluateOpenPBROpaqueDiffuseBounce(v2Inputs.core, direction, radiance);
            #endif
            VividAccumulateOpenPBROpaqueLight(
                openpbr_scale_diffuse_specular(openpbr_eval(prepared, direction), radiance), result);
        }
        if (twoSidedFoliage)
        {
            result.diffuseLighting += EvaluateVividTwoSidedFoliageTransmission(
                v2Inputs, baseNormal, viewDirectionWS, direction, light.color * attenuation, localShadow, surfaceAO);
        }
        else if (thinWalledTransmissive)
        {
            result.diffuseLighting += EvaluateVividThinWalledTransmission(
                v2Inputs, baseNormal, viewDirectionWS, direction, light.color * attenuation, localShadow, surfaceAO);
        }
    }
}

void EvaluateDeferredOpenPBRV2ClusterPunctuals(
    VividOpenPBRV2Inputs v2Inputs,
    OpenPBR_ResolvedInputs resolved,
    OpenPBR_PreparedBsdf prepared,
    float3 positionWS,
    float3 baseNormal,
    float3 coatNormal,
    float3 viewDirectionWS,
    float surfaceAO,
    bool twoSidedFoliage,
    bool thinWalledTransmissive,
    uint shadowedOffset,
    uint shadowedCount,
    uint unshadowedOffset,
    uint unshadowedCount,
    bool shadowActive,
    uint4 shadowMaskBits,
    uint prunedOffset,
    uint prunedCount,
    uint rawPrunedCount,
    inout VividSimpleSlabDeferredLighting result,
    inout float3 diffuseBounce)
{
    bool directPruned = CanUseDirectPrunedLocalShadowSlots(
        shadowActive, prunedOffset, prunedCount, rawPrunedCount, shadowedOffset, shadowedCount);

    [loop]
    for (uint s = 0u; s < shadowedCount; ++s)
    {
        uint lightSlot = directPruned
            ? _VSMPrunedLightIndices[prunedOffset + s]
            : _CulledLightDataGrid[shadowedOffset + s];
        #if defined(VIVID_DEFERRED_WAVE_INTRINSICS)
            lightSlot = WaveReadLaneFirst(lightSlot);
        #endif
        if (_VividLocalLightTotalCapacity != 0u && lightSlot >= _VividLocalLightTotalCapacity)
            continue;
        PunctualLightData light = GetPunctualLight((int)lightSlot);
        EvaluateDeferredOpenPBRV2SinglePunctualLight(
            v2Inputs, resolved, prepared, positionWS, baseNormal, coatNormal, viewDirectionWS,
            surfaceAO, twoSidedFoliage, thinWalledTransmissive, light, lightSlot,
            true, shadowActive, shadowMaskBits, prunedOffset, prunedCount, directPruned, s,
            result, diffuseBounce);
    }

    [loop]
    for (uint u = 0u; u < unshadowedCount; ++u)
    {
        uint lightSlot = _CulledLightDataGrid[unshadowedOffset + u];
        #if defined(VIVID_DEFERRED_WAVE_INTRINSICS)
            lightSlot = WaveReadLaneFirst(lightSlot);
        #endif
        if (_VividLocalLightTotalCapacity != 0u && lightSlot >= _VividLocalLightTotalCapacity)
            continue;
        PunctualLightData light = GetPunctualLight((int)lightSlot);
        EvaluateDeferredOpenPBRV2SinglePunctualLight(
            v2Inputs, resolved, prepared, positionWS, baseNormal, coatNormal, viewDirectionWS,
            surfaceAO, twoSidedFoliage, thinWalledTransmissive, light, lightSlot,
            false, false, 0u, 0u, 0u, false, 0u,
            result, diffuseBounce);
    }
}

bool TryEvaluateDeferredOpenPBRV2Lighting(VividSurfaceSummaryData summary,
    uint2 pixelCoord, float3 positionWS, out VividSimpleSlabDeferredLighting result,
    out float3 diffuseBounce)
{
    result = (VividSimpleSlabDeferredLighting)0;
    diffuseBounce = 0.0f;
    if (_VividOpenPBRLutsReady == 0u || _SubstrateClosureBufferEnabled == 0u)
        return false;

    VividOpenPBRV2Inputs v2Inputs;
    VividSubstratePixelHeader header;
    if (!VividTryLoadSubstrateOpenPBRV2Single(_SubstrateClosureBuffer, pixelCoord, v2Inputs, header))
        return false;

    OpenPBR_ResolvedInputs resolved;
    if (!VividTryResolveOpenPBRV2Inputs(v2Inputs, resolved))
        return false;

    bool thinWalledTransmissive = (header.flags & VIVID_SUBSTRATE_FLAG_THIN_WALLED) != 0u;
    bool twoSidedFoliage = thinWalledTransmissive
        && ((header.featureMask & VIVID_SUBSTRATE_FEATURE_SUBSURFACE) != 0u);
    float surfaceAO = saturate(summary.ambientOcclusion);

    float3 viewDirectionWS = SafeNormalize(GetWorldSpaceCameraViewDir(positionWS));
    VividClampOpaqueDeferredBasisToView(resolved.geometry_basis, viewDirectionWS);
    if (resolved.coat_weight > 0.0f && v2Inputs.hasIndependentCoatNormal != 0u)
        VividClampOpaqueDeferredBasisToView(resolved.geometry_coat_basis, viewDirectionWS);
    else
        resolved.geometry_coat_basis = resolved.geometry_basis;
    float3 baseNormal = resolved.geometry_basis.n;
    float3 coatNormal = resolved.geometry_coat_basis.n;
    v2Inputs.core.normalWS = baseNormal;
    v2Inputs.coatNormalWS = coatNormal;

    VividLightCluster cluster = VividLight::Cluster(pixelCoord, positionWS);
    VividDeferredLocalShadowContext localShadowCtx = (VividDeferredLocalShadowContext)0;
    VividLocalLightRange punctuals = (VividLocalLightRange)0;
    if (_PunctualLightCount > 0u)
        punctuals = cluster.Punctuals();
    if (punctuals.HasAny() || _AreaLightCount > 0u)
        localShadowCtx = CreateDeferredLocalShadowContext(pixelCoord, cluster);

    // Phase 1: Prepare OpenPBR V2 BSDF, compute directional albedo components, and immediately evaluate
    // Directional + Punctual direct lighting so OpenPBR_PreparedBsdf (~65+ VGPRs) dies completely
    // before Indirect IBL/Lumen sampling and optional LTC Area Light evaluation.
    VividOpenPBRV2AlbedoComponents comp;
    VividSimpleSlabDeferredLighting directResult = (VividSimpleSlabDeferredLighting)0;
    {
        OpenPBR_PreparedBsdf prepared = VividPrepareOpenPBRV2(resolved, viewDirectionWS);
        comp = VividEvaluateOpenPBRV2AlbedoComponents(v2Inputs, resolved, prepared, viewDirectionWS);

        VividDirectionalLightRange dirLights = VividLight::Directionals();
        DirectionalLightData dirLight;
        uint dirIndex;
        [loop]
        while (dirLights.Next(dirLight, dirIndex))
        {
            float shadow = EvaluateDeferredDirectionalShadowAttenuation(pixelCoord, dirIndex, dirLight);
            float3 lightDir = SafeNormalize(dirLight.directionWS);
            bool frontLit = dot(baseNormal, lightDir) > 0.0f
                || (resolved.coat_weight > 0.0f && dot(coatNormal, lightDir) > 0.0f);
            if (shadow > 0.0f && frontLit)
            {
                float3 radiance = max(dirLight.color, 0.0f) * shadow;
                #if defined(VIVID_SSGI_SOURCE)
                    diffuseBounce += VividEvaluateOpenPBROpaqueDiffuseBounce(v2Inputs.core, lightDir, radiance);
                #endif
                VividAccumulateOpenPBROpaqueLight(
                    openpbr_scale_diffuse_specular(openpbr_eval(prepared, lightDir), radiance), directResult);
            }
            if (twoSidedFoliage)
            {
                directResult.diffuseLighting += EvaluateVividTwoSidedFoliageTransmission(
                    v2Inputs, baseNormal, viewDirectionWS, lightDir, dirLight.color, shadow, surfaceAO);
            }
            else if (thinWalledTransmissive)
            {
                directResult.diffuseLighting += EvaluateVividThinWalledTransmission(
                    v2Inputs, baseNormal, viewDirectionWS, lightDir, dirLight.color, shadow, surfaceAO);
            }
        }

        [branch]
        if (punctuals.HasAny())
        {
            #if defined(VIVID_DEFERRED_WAVE_INTRINSICS)
            [loop]
            for (;;)
            {
                uint scalarCluster = WaveReadLaneFirst(cluster.flatCellIndex);
                if (cluster.flatCellIndex == scalarCluster)
                {
                    EvaluateDeferredOpenPBRV2ClusterPunctuals(
                        v2Inputs, resolved, prepared, positionWS, baseNormal, coatNormal, viewDirectionWS,
                        surfaceAO, twoSidedFoliage, thinWalledTransmissive,
                        WaveReadLaneFirst(punctuals.shadowedOffset),
                        WaveReadLaneFirst(punctuals.shadowedCount),
                        WaveReadLaneFirst(punctuals.unshadowedOffset),
                        WaveReadLaneFirst(punctuals.unshadowedCount),
                        WaveReadLaneFirst(localShadowCtx.active ? 1u : 0u) != 0u,
                        localShadowCtx.maskBits,
                        WaveReadLaneFirst(localShadowCtx.prunedOffset),
                        WaveReadLaneFirst(localShadowCtx.prunedCount),
                        WaveReadLaneFirst(localShadowCtx.rawPrunedCount),
                        directResult, diffuseBounce);
                    break;
                }
            }
            #else
            EvaluateDeferredOpenPBRV2ClusterPunctuals(
                v2Inputs, resolved, prepared, positionWS, baseNormal, coatNormal, viewDirectionWS,
                surfaceAO, twoSidedFoliage, thinWalledTransmissive,
                punctuals.shadowedOffset,
                punctuals.shadowedCount,
                punctuals.unshadowedOffset,
                punctuals.unshadowedCount,
                localShadowCtx.active,
                localShadowCtx.maskBits,
                localShadowCtx.prunedOffset,
                localShadowCtx.prunedCount,
                localShadowCtx.rawPrunedCount,
                directResult, diffuseBounce);
            #endif
        }
    }

    // Phase 2: Indirect IBL + Lumen GI/Reflections (OpenPBR_PreparedBsdf registers already freed).
    VividLightingLoopContext lightLoop = VividLightingLoop::CreateFromCluster(cluster);
    bool realtimeOpenPbrDiffuse = false;
    #if defined(VIVID_REALTIME_DIFFUSE_GI)
        realtimeOpenPbrDiffuse = _RealtimeOpenPbrDiffuse != 0u;
    #endif
    result = VividEvaluateOpenPBRV2Indirect(
        v2Inputs, resolved, comp, lightLoop,
        positionWS, viewDirectionWS, surfaceAO,
        LoadVividRealtimeDiffuseGI(pixelCoord, summary.diffuseAlbedo, twoSidedFoliage), realtimeOpenPbrDiffuse,
        LoadVividRealtimeRoughSpecular(pixelCoord), VividHasRealtimeRoughSpecular(),
        LoadVividRealtimeLumenReflections(pixelCoord), VividHasRealtimeLumenReflections());
    result.diffuseLighting += directResult.diffuseLighting;
    result.specularLighting += directResult.specularLighting;

    // Phase 3: Optional Clustered Area Lights (LTC).
    [branch]
    if (_AreaLightCount > 0u)
    {
        VividLocalLightRange areas = cluster.Areas();
        if (areas.HasAny())
        {
            VividOpenPBRV2AreaPreLight v2AreaPreLight = VividPrepareOpenPBRV2AreaLight(
                resolved, comp, viewDirectionWS);
            uint areaLightIndex;
            bool isShadowed;
            [loop]
            while (areas.NextSlot(areaLightIndex, isShadowed))
            {
                float areaShadow = isShadowed ? EvaluateDeferredAreaShadowAttenuation(localShadowCtx, areaLightIndex) : 1.0f;
                if (areaShadow > 0.0f)
                {
                    float3 areaBounce;
                    OpenPBR_DiffuseSpecular contrib = VividEvaluateOpenPBRV2AreaLight(
                        v2Inputs, resolved, comp, v2AreaPreLight, positionWS,
                        VividLight::FetchArea(areaLightIndex), areaBounce);
                    contrib.diffuse *= areaShadow;
                    contrib.specular *= areaShadow;
                    VividAccumulateOpenPBROpaqueLight(contrib, result);
                    #if defined(VIVID_SSGI_SOURCE)
                        diffuseBounce += areaBounce * areaShadow;
                    #endif
                }
            }
        }
    }
    return true;
}

// Phase 2.2 Tier 3 physical Multi-Closure evaluator (2..4 OpenPBR closures with independent
// normals, HorizontalMix, and physical VerticalLayer Fresnel + Beer-Lambert attenuation).
bool TryEvaluateDeferredSubstrateMultiClosureLighting(VividSurfaceSummaryData summary,
    uint2 pixelCoord, float3 positionWS, out VividSimpleSlabDeferredLighting result,
    out float3 diffuseBounce)
{
    result = (VividSimpleSlabDeferredLighting)0;
    diffuseBounce = 0.0f;
    if (_VividOpenPBRLutsReady == 0u || _SubstrateClosureBufferEnabled == 0u)
        return false;

    VividSubstratePixelHeader header;
    VividOpenPBRV2Inputs closures[VIVID_SUBSTRATE_MAX_CLOSURES_PER_PIXEL];
    VividSubstrateOperatorDesc operators[VIVID_SUBSTRATE_MAX_OPERATORS_PER_PIXEL];
    if (!VividTryLoadSubstrateMultiClosure(_SubstrateClosureBuffer, pixelCoord, header, closures, operators))
        return false;

    float3 viewDirectionWS = SafeNormalize(GetWorldSpaceCameraViewDir(positionWS));
    OpenPBR_ResolvedInputs resolvedList[VIVID_SUBSTRATE_MAX_CLOSURES_PER_PIXEL];
    OpenPBR_PreparedBsdf preparedList[VIVID_SUBSTRATE_MAX_CLOSURES_PER_PIXEL];
    VividOpenPBRV2AlbedoComponents compList[VIVID_SUBSTRATE_MAX_CLOSURES_PER_PIXEL];
    OpenPBR_DiffuseSpecular albedoList[VIVID_SUBSTRATE_MAX_CLOSURES_PER_PIXEL];
    bool closureFrontFacing[VIVID_SUBSTRATE_MAX_CLOSURES_PER_PIXEL];

    [unroll]
    for (uint c = 0u; c < VIVID_SUBSTRATE_MAX_CLOSURES_PER_PIXEL; ++c)
    {
        closureFrontFacing[c] = false;
        albedoList[c] = openpbr_make_zero_diffuse_specular();
        compList[c] = (VividOpenPBRV2AlbedoComponents)0;
        resolvedList[c] = openpbr_make_default_resolved_inputs();
        if (c < header.closureCount)
        {
            if (!VividTryResolveOpenPBRV2Inputs(closures[c], resolvedList[c]))
                return false;
            VividClampOpaqueDeferredBasisToView(resolvedList[c].geometry_basis, viewDirectionWS);
            if (resolvedList[c].coat_weight > 0.0f && closures[c].hasIndependentCoatNormal != 0u)
                VividClampOpaqueDeferredBasisToView(resolvedList[c].geometry_coat_basis, viewDirectionWS);
            else
                resolvedList[c].geometry_coat_basis = resolvedList[c].geometry_basis;
            closures[c].core.normalWS = resolvedList[c].geometry_basis.n;
            closures[c].coatNormalWS = resolvedList[c].geometry_coat_basis.n;
            closureFrontFacing[c] = true;
            preparedList[c] = VividPrepareOpenPBRV2(resolvedList[c], viewDirectionWS);
            compList[c] = VividEvaluateOpenPBRV2AlbedoComponents(
                closures[c], resolvedList[c], preparedList[c], viewDirectionWS);
            albedoList[c] = openpbr_make_diffuse_specular(
                compList[c].diffuse,
                compList[c].baseSpecular + compList[c].coatSpecular + compList[c].fuzzSpecular);
        }
    }

    float3 viewWeights[VIVID_SUBSTRATE_MAX_CLOSURES_PER_PIXEL];
    float3 indirectDiffWeights[VIVID_SUBSTRATE_MAX_CLOSURES_PER_PIXEL];
    float3 indirectSpecWeights[VIVID_SUBSTRATE_MAX_CLOSURES_PER_PIXEL];
    VividComputeMultiClosureIndirectWeights(
        header.closureCount, closures, albedoList, operators, viewDirectionWS,
        viewWeights, indirectDiffWeights, indirectSpecWeights);

    VividLightCluster cluster = VividLight::Cluster(pixelCoord, positionWS);
    VividLightingLoopContext lightLoop = VividLightingLoop::CreateFromCluster(cluster);
    bool realtimeOpenPbrDiffuse = false;
    #if defined(VIVID_REALTIME_DIFFUSE_GI)
        realtimeOpenPbrDiffuse = _RealtimeOpenPbrDiffuse != 0u;
    #endif
    float4 realtimeDiffuseGI = LoadVividRealtimeDiffuseGI(pixelCoord, summary.diffuseAlbedo);
    float4 realtimeRoughSpecular = LoadVividRealtimeRoughSpecular(pixelCoord);
    bool hasRealtimeRoughSpecular = VividHasRealtimeRoughSpecular();
    float3 lumenReflections = LoadVividRealtimeLumenReflections(pixelCoord);
    bool hasLumenReflections = VividHasRealtimeLumenReflections();
    float ao = saturate(summary.ambientOcclusion);

    // 1. Indirect lighting accumulated across all closures with independent normals
    [unroll]
    for (uint c = 0u; c < VIVID_SUBSTRATE_MAX_CLOSURES_PER_PIXEL; ++c)
    {
        if (c < header.closureCount && closureFrontFacing[c])
        {
            bool isTopClosure = (c + 1u) == header.closureCount;
            VividSimpleSlabDeferredLighting cIndirect = VividEvaluateOpenPBRV2Indirect(
                closures[c], resolvedList[c], compList[c], lightLoop,
                positionWS, viewDirectionWS, ao,
                realtimeDiffuseGI, realtimeOpenPbrDiffuse,
                realtimeRoughSpecular, hasRealtimeRoughSpecular,
                lumenReflections, hasLumenReflections && isTopClosure);
            float3 wDiff = indirectDiffWeights[c];
            float3 wSpec = indirectSpecWeights[c];
            result.indirectDiffuseLighting += cIndirect.indirectDiffuseLighting * wDiff;
            result.indirectSpecularLighting += cIndirect.indirectSpecularLighting * wSpec;
            result.diffuseLighting += cIndirect.diffuseLighting * wDiff;
            result.specularLighting += cIndirect.specularLighting * wSpec;
        }
    }

    // 2. Direct directional lights
    VividDirectionalLightRange dirLights = VividLight::Directionals();
    DirectionalLightData dirLight;
    uint dirIndex;
    [loop]
    while (dirLights.Next(dirLight, dirIndex))
    {
        float shadow = EvaluateDeferredDirectionalShadowAttenuation(pixelCoord, dirIndex, dirLight);
        float3 lightDir = SafeNormalize(dirLight.directionWS);
        float3 radiance = max(dirLight.color, 0.0f) * shadow;
        float3 directWeights[VIVID_SUBSTRATE_MAX_CLOSURES_PER_PIXEL];
        VividComputeMultiClosureDirectWeights(
            header.closureCount, closures, operators, viewWeights, lightDir, directWeights);

        [unroll]
        for (uint c = 0u; c < VIVID_SUBSTRATE_MAX_CLOSURES_PER_PIXEL; ++c)
        {
            if (c < header.closureCount && closureFrontFacing[c])
            {
                float3 n = resolvedList[c].geometry_basis.n;
                float3 cn = resolvedList[c].geometry_coat_basis.n;
                if (dot(n, lightDir) > 0.0f || (resolvedList[c].coat_weight > 0.0f && dot(cn, lightDir) > 0.0f))
                {
                    float3 wRad = radiance * directWeights[c];
                    diffuseBounce += VividEvaluateOpenPBROpaqueDiffuseBounce(closures[c].core, lightDir, wRad);
                    VividAccumulateOpenPBROpaqueLight(
                        openpbr_scale_diffuse_specular(openpbr_eval(preparedList[c], lightDir), wRad), result);
                }
            }
        }
    }

    // 3. Direct punctual lights
    VividDeferredLocalShadowContext localShadowCtx = CreateDeferredLocalShadowContext(pixelCoord, cluster);
    VividLocalLightRange punctuals = cluster.Punctuals();
    PunctualLightData light;
    uint punctualLightIndex;
    bool isShadowed;
    [loop]
    while (punctuals.NextPunctual(light, punctualLightIndex, isShadowed))
    {
        float3 direction;
        float4 distances;
        GetVividPunctualLightVectors(positionWS, light, direction, distances);
        if (distances.y <= VIVID_SIMPLE_SLAB_MIN_PUNCTUAL_DISTANCE_SQ)
            continue;
        float attenuation = VividPunctualLightAttenuationWithDistanceModification(
            light, positionWS - light.positionWS, distances);
        if (isShadowed)
            attenuation *= EvaluateDeferredLocalShadowAttenuation(localShadowCtx, punctualLightIndex, light);
        if (attenuation <= 0.0f)
            continue;
        float3 radiance = max(light.color, 0.0f) * attenuation;
        float3 directWeights[VIVID_SUBSTRATE_MAX_CLOSURES_PER_PIXEL];
        VividComputeMultiClosureDirectWeights(
            header.closureCount, closures, operators, viewWeights, direction, directWeights);

        [unroll]
        for (uint c = 0u; c < VIVID_SUBSTRATE_MAX_CLOSURES_PER_PIXEL; ++c)
        {
            if (c < header.closureCount && closureFrontFacing[c])
            {
                float3 n = resolvedList[c].geometry_basis.n;
                float3 cn = resolvedList[c].geometry_coat_basis.n;
                if (dot(n, direction) > 0.0f || (resolvedList[c].coat_weight > 0.0f && dot(cn, direction) > 0.0f))
                {
                    float3 wRad = radiance * directWeights[c];
                    diffuseBounce += VividEvaluateOpenPBROpaqueDiffuseBounce(closures[c].core, direction, wRad);
                    VividAccumulateOpenPBROpaqueLight(
                        openpbr_scale_diffuse_specular(openpbr_eval(preparedList[c], direction), wRad), result);
                }
            }
        }
    }

    // 4. Area lights (LTC weighted by indirect diffuse/specular transmission weights)
    VividLocalLightRange areas = cluster.Areas();
    uint areaLightIndex;
    [loop]
    while (areas.NextSlot(areaLightIndex, isShadowed))
    {
        float areaShadow = isShadowed ? EvaluateDeferredAreaShadowAttenuation(localShadowCtx, areaLightIndex) : 1.0f;
        if (areaShadow <= 0.0f)
            continue;
        AreaLightData areaLight = VividLight::FetchArea(areaLightIndex);
        [unroll]
        for (uint c = 0u; c < VIVID_SUBSTRATE_MAX_CLOSURES_PER_PIXEL; ++c)
        {
            if (c < header.closureCount && closureFrontFacing[c])
            {
                float3 areaBounce;
                OpenPBR_DiffuseSpecular contrib = VividEvaluateOpenPBRV2AreaLight(
                    closures[c], resolvedList[c], compList[c], positionWS, viewDirectionWS,
                    areaLight, areaBounce);
                contrib.diffuse *= indirectDiffWeights[c] * areaShadow;
                contrib.specular *= indirectSpecWeights[c] * areaShadow;
                VividAccumulateOpenPBROpaqueLight(contrib, result);
                diffuseBounce += areaBounce * (indirectDiffWeights[c] * areaShadow);
            }
        }
    }

    return true;
}

void EvaluateDeferredFastSlabClusterPunctuals(
    VividSimpleSlabData slab,
    VividSimpleSlabEnergy energy,
    float3 positionWS,
    float3 viewDirectionWS,
    uint shadowedOffset,
    uint shadowedCount,
    uint unshadowedOffset,
    uint unshadowedCount,
    bool shadowActive,
    uint4 shadowMaskBits,
    uint prunedOffset,
    uint prunedCount,
    uint rawPrunedCount,
    inout VividSimpleSlabDirectLighting directLighting)
{
    bool directPruned = CanUseDirectPrunedLocalShadowSlots(
        shadowActive, prunedOffset, prunedCount, rawPrunedCount, shadowedOffset, shadowedCount);

    [loop]
    for (uint s = 0u; s < shadowedCount; ++s)
    {
        uint lightSlot = directPruned
            ? _VSMPrunedLightIndices[prunedOffset + s]
            : _CulledLightDataGrid[shadowedOffset + s];
        #if defined(VIVID_DEFERRED_WAVE_INTRINSICS)
            lightSlot = WaveReadLaneFirst(lightSlot);
        #endif
        if (_VividLocalLightTotalCapacity != 0u && lightSlot >= _VividLocalLightTotalCapacity)
            continue;
        PunctualLightData light = GetPunctualLight((int)lightSlot);
        float localShadow = EvaluateDeferredLocalShadowAttenuationIndexed(
            shadowActive, shadowMaskBits, prunedOffset, prunedCount,
            directPruned, s, lightSlot, light.shadowStrength);
        if (localShadow <= 0.0f)
            continue;
        VividAccumulateSimpleSlabDirectLighting(
            VividScaleSimpleSlabDirectLighting(
                VividEvaluateSimpleSlabPunctualLight(slab, energy, positionWS, viewDirectionWS, light),
                localShadow.xxx),
            directLighting);
    }

    [loop]
    for (uint u = 0u; u < unshadowedCount; ++u)
    {
        uint lightSlot = _CulledLightDataGrid[unshadowedOffset + u];
        #if defined(VIVID_DEFERRED_WAVE_INTRINSICS)
            lightSlot = WaveReadLaneFirst(lightSlot);
        #endif
        if (_VividLocalLightTotalCapacity != 0u && lightSlot >= _VividLocalLightTotalCapacity)
            continue;
        PunctualLightData light = GetPunctualLight((int)lightSlot);
        VividAccumulateSimpleSlabDirectLighting(
            VividEvaluateSimpleSlabPunctualLight(slab, energy, positionWS, viewDirectionWS, light),
            directLighting);
    }
}

VividSimpleSlabDeferredLighting EvaluateDeferredFastSlabLighting(
    VividSurfaceSummaryData summary, uint2 pixelCoord, float3 positionWS)
{
    VividSimpleSlabData slab = BuildVividSimpleSlabData(summary);
    float3 viewDirectionWS = SafeNormalize(GetWorldSpaceCameraViewDir(positionWS));
    VividSimpleSlabPreLightData preLight =
        VividPrepareSimpleSlabDeferredLighting(slab, viewDirectionWS);
    VividLightCluster cluster = VividLight::Cluster(pixelCoord, positionWS);
    VividLightingLoopContext lightLoop = VividLightingLoop::CreateFromCluster(cluster);
    VividSimpleSlabIndirectLighting indirectLighting = VividEvaluateSimpleSlabIndirectLighting(
        summary, slab, preLight, lightLoop, positionWS, viewDirectionWS,
        LoadVividRealtimeDiffuseGI(pixelCoord, summary.diffuseAlbedo),
        LoadVividRealtimeRoughSpecular(pixelCoord), VividHasRealtimeRoughSpecular(),
        LoadVividRealtimeLumenReflections(pixelCoord), VividHasRealtimeLumenReflections());
    VividSimpleSlabDirectLighting directLighting = VividCreateEmptySimpleSlabDirectLighting();

    VividDirectionalLightRange dirLights = VividLight::Directionals();
    DirectionalLightData dirLight;
    uint dirIndex;
    [loop]
    while (dirLights.Next(dirLight, dirIndex))
    {
        float shadow = EvaluateDeferredDirectionalShadowAttenuation(pixelCoord, dirIndex, dirLight);
        VividAccumulateSimpleSlabDirectLighting(
            VividEvaluateSimpleSlabDirectionalLight(slab, preLight.energy, viewDirectionWS, dirLight, shadow),
            directLighting);
    }

    VividDeferredLocalShadowContext localShadowCtx = CreateDeferredLocalShadowContext(pixelCoord, cluster);
    VividLocalLightRange punctuals = cluster.Punctuals();
    bool isShadowed;
    if (punctuals.HasAny())
    {
        #if defined(VIVID_DEFERRED_WAVE_INTRINSICS)
        [loop]
        for (;;)
        {
            uint scalarCluster = WaveReadLaneFirst(cluster.flatCellIndex);
            if (cluster.flatCellIndex == scalarCluster)
            {
                EvaluateDeferredFastSlabClusterPunctuals(
                    slab, preLight.energy, positionWS, viewDirectionWS,
                    WaveReadLaneFirst(punctuals.shadowedOffset),
                    WaveReadLaneFirst(punctuals.shadowedCount),
                    WaveReadLaneFirst(punctuals.unshadowedOffset),
                    WaveReadLaneFirst(punctuals.unshadowedCount),
                    WaveReadLaneFirst(localShadowCtx.active ? 1u : 0u) != 0u,
                    localShadowCtx.maskBits,
                    WaveReadLaneFirst(localShadowCtx.prunedOffset),
                    WaveReadLaneFirst(localShadowCtx.prunedCount),
                    WaveReadLaneFirst(localShadowCtx.rawPrunedCount),
                    directLighting);
                break;
            }
        }
        #else
        EvaluateDeferredFastSlabClusterPunctuals(
            slab, preLight.energy, positionWS, viewDirectionWS,
            punctuals.shadowedOffset,
            punctuals.shadowedCount,
            punctuals.unshadowedOffset,
            punctuals.unshadowedCount,
            localShadowCtx.active,
            localShadowCtx.maskBits,
            localShadowCtx.prunedOffset,
            localShadowCtx.prunedCount,
            localShadowCtx.rawPrunedCount,
            directLighting);
        #endif
    }

    VividLocalLightRange areas = cluster.Areas();
    uint areaLightIndex;
    [loop]
    while (areas.NextSlot(areaLightIndex, isShadowed))
    {
        float areaShadow = isShadowed ? EvaluateDeferredAreaShadowAttenuation(localShadowCtx, areaLightIndex) : 1.0f;
        if (areaShadow <= 0.0f)
            continue;
        AreaLightData areaLight = VividLight::FetchArea(areaLightIndex);
        VividAccumulateSimpleSlabDirectLighting(
            VividScaleSimpleSlabDirectLighting(
                VividEvaluateSimpleSlabAreaLight(slab, preLight, positionWS, areaLight),
                areaShadow.xxx),
            directLighting);
    }

    return VividComposeSimpleSlabDeferredLighting(directLighting, indirectLighting, preLight.energy);
}

float3 VividDeferredFresnelSchlick(float3 specularF0, float cosTheta)
{
    return VividSimpleSlabEvaluateSchlickFresnel(specularF0, cosTheta);
}

float VividDeferredRecoverMetallicChannel(
    float diffuseAlbedo,
    float specularF0)
{
    // Standard metallic workflow:
    // D = C * (1 - M), F0 = 0.04 * (1 - M) + C * M.
    // Eliminating C gives a quadratic in (1 - M). Prefer the farther
    // physically-valid root; the nearer root is the pure-metal solution.
    // ABI v1 is intentionally dielectric-biased in the irreducibly ambiguous
    // dark-color range where both roots are physically valid (max C <= 0.04).
    float coefficient = max(diffuseAlbedo + specularF0, 0.0);
    float discriminant = max(
        coefficient * coefficient - 0.16 * max(diffuseAlbedo, 0.0),
        0.0);
    float root = sqrt(discriminant);
    float oneMinusMetallicNear = (coefficient - root) * 12.5;
    float oneMinusMetallicFar = (coefficient + root) * 12.5;
    float oneMinusMetallic = oneMinusMetallicFar <= 1.0 + (1.0 / 255.0)
        ? oneMinusMetallicFar
        : oneMinusMetallicNear;
    return 1.0 - saturate(oneMinusMetallic);
}

float VividDeferredTopLayerOpacity(VividDualSlabLayerData topLayer)
{
    float maxDiffuseAlbedo = max(
        topLayer.diffuseAlbedo.x,
        max(topLayer.diffuseAlbedo.y, topLayer.diffuseAlbedo.z));
    // D + F0 = C + 0.04 * (1 - M). The largest channel therefore selects
    // max(C), avoiding the ambiguous secondary root from dark color channels.
    float3 coefficients = topLayer.diffuseAlbedo + topLayer.specularF0;
    float diffuseChannel = topLayer.diffuseAlbedo.x;
    float specularChannel = topLayer.specularF0.x;
    if (coefficients.y > coefficients.x)
    {
        diffuseChannel = topLayer.diffuseAlbedo.y;
        specularChannel = topLayer.specularF0.y;
    }
    if (coefficients.z > max(coefficients.x, coefficients.y))
    {
        diffuseChannel = topLayer.diffuseAlbedo.z;
        specularChannel = topLayer.specularF0.z;
    }
    float metallic = VividDeferredRecoverMetallicChannel(
        diffuseChannel,
        specularChannel);
    return saturate(maxDiffuseAlbedo + metallic);
}

float3 VividDeferredVerticalDirectionalTransmittance(
    VividSurfaceSummaryData topSummary,
    VividDualSlabLayerData topLayer,
    float3 viewDirectionWS,
    float3 lightDirectionWS)
{
    float3 viewFresnel = VividDeferredFresnelSchlick(
        topSummary.specularF0,
        dot(topSummary.normalWS, viewDirectionWS));
    float3 lightFresnel = VividDeferredFresnelSchlick(
        topSummary.specularF0,
        dot(topSummary.normalWS, lightDirectionWS));
    return saturate((1.0 - viewFresnel) * (1.0 - lightFresnel))
        * (1.0 - VividDeferredTopLayerOpacity(topLayer));
}

float3 VividDeferredVerticalEnvironmentTransmittance(
    VividDualSlabLayerData topLayer,
    VividSimpleSlabEnergy topEnergy)
{
    return topEnergy.diffuseTransmission
        * (1.0 - VividDeferredTopLayerOpacity(topLayer));
}

VividSurfaceSummaryData BuildVividDualSlabTopSummary(
    VividSurfaceSummaryData baseSummary,
    VividDualSlabLayerData topLayer)
{
    VividSurfaceSummaryData topSummary = baseSummary;
    topSummary.diffuseAlbedo = topLayer.diffuseAlbedo;
    topSummary.specularF0 = topLayer.specularF0;
    topSummary.perceptualRoughness = topLayer.perceptualRoughness;
    topSummary.emissive = 0.0;
    return topSummary;
}

VividSimpleSlabDeferredLighting EvaluateDeferredDualSlabLighting(
    VividSurfaceSummaryData baseSummary,
    VividDualSlabLayerData topLayer,
    uint2 pixelCoord,
    float3 positionWS)
{
    float layerWeight = saturate(topLayer.layerWeight);
    bool isVerticalLayer = VividHasDeferredExportFlag(
        baseSummary.deferredExportHeader,
        VIVID_DEFERRED_EXPORT_FLAG_VERTICAL_LAYER);
    VividSurfaceSummaryData topSummary = BuildVividDualSlabTopSummary(baseSummary, topLayer);
    VividSimpleSlabData baseSimpleSlab = BuildVividSimpleSlabData(baseSummary);
    VividSimpleSlabData topSimpleSlab = BuildVividSimpleSlabData(topSummary);
    float3 viewDirectionWS = SafeNormalize(GetWorldSpaceCameraViewDir(positionWS));
    VividSimpleSlabPreLightData basePreLightData =
        VividPrepareSimpleSlabDeferredLighting(baseSimpleSlab, viewDirectionWS);
    VividSimpleSlabPreLightData topPreLightData =
        VividPrepareSimpleSlabDeferredLighting(topSimpleSlab, viewDirectionWS);
    VividSimpleSlabEnergy baseEnergy = basePreLightData.energy;
    VividSimpleSlabEnergy topEnergy = topPreLightData.energy;
    VividSimpleSlabDirectLighting baseSimpleDirectLighting = VividCreateEmptySimpleSlabDirectLighting();
    VividSimpleSlabDirectLighting topSimpleDirectLighting = VividCreateEmptySimpleSlabDirectLighting();
    VividLightCluster cluster = VividLight::Cluster(pixelCoord, positionWS);
    VividLightingLoopContext lightLoop = VividLightingLoop::CreateFromCluster(cluster);

    float3 topWeight = layerWeight.xxx;
    float3 environmentTransmittance =
        VividDeferredVerticalEnvironmentTransmittance(topLayer, topEnergy);
    float3 baseEnvironmentWeight = isVerticalLayer
        ? lerp(1.0.xxx, environmentTransmittance, layerWeight)
        : (1.0 - layerWeight).xxx;
    float4 realtimeRoughSpecular = LoadVividRealtimeRoughSpecular(pixelCoord);
    bool hasRealtimeRoughSpecular = VividHasRealtimeRoughSpecular();
    float3 realtimeLumenReflections = LoadVividRealtimeLumenReflections(pixelCoord);
    bool hasRealtimeLumenReflections = VividHasRealtimeLumenReflections();
    VividSimpleSlabIndirectLighting baseIndirectLighting = VividEvaluateSimpleSlabIndirectLighting(
        baseSummary, baseSimpleSlab, basePreLightData, lightLoop, positionWS, viewDirectionWS,
        LoadVividRealtimeDiffuseGI(pixelCoord, baseSummary.diffuseAlbedo),
        realtimeRoughSpecular, hasRealtimeRoughSpecular,
        realtimeLumenReflections, hasRealtimeLumenReflections);
    VividSimpleSlabIndirectLighting topIndirectLighting = VividEvaluateSimpleSlabIndirectLighting(
        topSummary, topSimpleSlab, topPreLightData, lightLoop, positionWS, viewDirectionWS,
        LoadVividRealtimeDiffuseGI(pixelCoord, topSummary.diffuseAlbedo),
        realtimeRoughSpecular, hasRealtimeRoughSpecular,
        realtimeLumenReflections, hasRealtimeLumenReflections);

    VividDirectionalLightRange dirLights = VividLight::Directionals();
    DirectionalLightData directionalLight;
    uint dirIndex;
    [loop]
    while (dirLights.Next(directionalLight, dirIndex))
    {
        float shadowAttenuation = EvaluateDeferredDirectionalShadowAttenuation(
            pixelCoord,
            dirIndex,
            directionalLight);
        float3 baseWeight = isVerticalLayer
            ? lerp(
                1.0.xxx,
                VividDeferredVerticalDirectionalTransmittance(
                    topSummary,
                    topLayer,
                    viewDirectionWS,
                    SafeNormalize(directionalLight.directionWS)),
                layerWeight)
            : (1.0 - layerWeight).xxx;
        VividAccumulateSimpleSlabDirectLighting(
            VividScaleSimpleSlabDirectLighting(
                VividEvaluateSimpleSlabDirectionalLight(
                    baseSimpleSlab,
                    baseEnergy,
                    viewDirectionWS,
                    directionalLight,
                    shadowAttenuation),
                baseWeight),
            baseSimpleDirectLighting);
        VividAccumulateSimpleSlabDirectLighting(
            VividScaleSimpleSlabDirectLighting(
                VividEvaluateSimpleSlabDirectionalLight(
                    topSimpleSlab,
                    topEnergy,
                    viewDirectionWS,
                    directionalLight,
                    shadowAttenuation),
                topWeight),
            topSimpleDirectLighting);
    }

    VividDeferredLocalShadowContext localShadowCtx = CreateDeferredLocalShadowContext(pixelCoord, cluster);
    VividLocalLightRange punctuals = cluster.Punctuals();
    PunctualLightData punctualLight;
    uint punctualLightIndex;
    bool isShadowed;
    [loop]
    while (punctuals.NextPunctual(punctualLight, punctualLightIndex, isShadowed))
    {
        float localShadow = isShadowed ? EvaluateDeferredLocalShadowAttenuation(localShadowCtx, punctualLightIndex, punctualLight) : 1.0f;
        if (localShadow <= 0.0f)
            continue;
        float3 lightDirectionWS;
        float4 lightDistances;
        GetVividPunctualLightVectors(
            positionWS,
            punctualLight,
            lightDirectionWS,
            lightDistances);
        float3 baseWeight = isVerticalLayer
            ? lerp(
                1.0.xxx,
                VividDeferredVerticalDirectionalTransmittance(
                    topSummary,
                    topLayer,
                    viewDirectionWS,
                    lightDirectionWS),
                layerWeight)
            : (1.0 - layerWeight).xxx;
        VividAccumulateSimpleSlabDirectLighting(
            VividScaleSimpleSlabDirectLighting(
                VividEvaluateSimpleSlabPunctualLight(
                    baseSimpleSlab,
                    baseEnergy,
                    positionWS,
                    viewDirectionWS,
                    punctualLight),
                baseWeight * localShadow),
            baseSimpleDirectLighting);
        VividAccumulateSimpleSlabDirectLighting(
            VividScaleSimpleSlabDirectLighting(
                VividEvaluateSimpleSlabPunctualLight(
                    topSimpleSlab,
                    topEnergy,
                    positionWS,
                    viewDirectionWS,
                    punctualLight),
                topWeight * localShadow),
            topSimpleDirectLighting);
    }

    VividLocalLightRange areas = cluster.Areas();
    uint areaLightIndex;
    [loop]
    while (areas.NextSlot(areaLightIndex, isShadowed))
    {
        float areaShadow = isShadowed ? EvaluateDeferredAreaShadowAttenuation(localShadowCtx, areaLightIndex) : 1.0f;
        if (areaShadow <= 0.0f)
            continue;
        AreaLightData areaLight = VividLight::FetchArea(areaLightIndex);
        VividAccumulateSimpleSlabDirectLighting(
            VividScaleSimpleSlabDirectLighting(
                VividEvaluateSimpleSlabAreaLight(baseSimpleSlab, basePreLightData, positionWS, areaLight),
                baseEnvironmentWeight * areaShadow),
            baseSimpleDirectLighting);
        VividAccumulateSimpleSlabDirectLighting(
            VividScaleSimpleSlabDirectLighting(
                VividEvaluateSimpleSlabAreaLight(topSimpleSlab, topPreLightData, positionWS, areaLight),
                topWeight * areaShadow),
            topSimpleDirectLighting);
    }

    VividSimpleSlabDeferredLighting result;
    result.indirectDiffuseLighting = baseIndirectLighting.diffuse * baseEnvironmentWeight
        + topIndirectLighting.diffuse * topWeight;
    result.screenSpaceReplaceableSpecularLighting = baseIndirectLighting.singleScatterSpecular * baseEnvironmentWeight
        + topIndirectLighting.singleScatterSpecular * topWeight;
    result.indirectSpecularLighting = result.screenSpaceReplaceableSpecularLighting
        + baseIndirectLighting.multipleScatterSpecular * baseEnvironmentWeight
        + topIndirectLighting.multipleScatterSpecular * topWeight;
    result.diffuseLighting = baseSimpleDirectLighting.diffuse + topSimpleDirectLighting.diffuse
        + result.indirectDiffuseLighting;
    result.specularLighting = baseSimpleDirectLighting.specular + topSimpleDirectLighting.specular
        + result.indirectSpecularLighting;
    // The single SSR signal is shared by both closures (Sidecar ABI v1 has one
    // normal/SSR trace). Match the exact weights of the replaced environment SS,
    // including vertical transmission, and preserve both MS lobes.
    result.screenSpaceReflectionFGD = baseEnergy.singleScatterSpecularAlbedo * baseEnvironmentWeight
        + topEnergy.singleScatterSpecularAlbedo * topWeight;
    // The pixel compositor adds combined material emission once, outside layers.
    return result;
}

// Stage 3.2 Tier 3 Hair/Fur BCSDF evaluator (UE5 Karis Far-Field Marschner +
// Zinke Dual Scattering + Yan Medulla + Lumen Diffuse GI / Reflections).
bool TryEvaluateDeferredHairLighting(
    VividSurfaceSummaryData summary,
    uint2 pixelCoord,
    float3 positionWS,
    out VividSimpleSlabDeferredLighting result,
    out float3 diffuseBounce)
{
    result = (VividSimpleSlabDeferredLighting)0;
    diffuseBounce = 0.0f.xxx;
    if (_SubstrateClosureBufferEnabled == 0u)
        return false;

    VividSubstrateHairInputs hair;
    VividSubstratePixelHeader header;
    if (!VividTryLoadSubstrateHair(_SubstrateClosureBuffer, pixelCoord, hair, header))
        return false;

    float3 viewDirectionWS = SafeNormalize(GetWorldSpaceCameraViewDir(positionWS));

    // summary.ambientOcclusion already carries hair.ambientOcclusion * SampleGTAO(pixelCoord).
    VividHairFurBSDFInputs bsdfIn = VividCreateDefaultHairFurBSDFInputs();
    bsdfIn.baseColor = hair.baseColor;
    bsdfIn.tangentWS = hair.tangentWS;
    bsdfIn.geomNormalWS = summary.normalWS;
    bsdfIn.roughness = hair.roughness;
    bsdfIn.radialRoughness = hair.radialRoughness;
    bsdfIn.cuticleAngleRad = hair.cuticleAngleRad;
    bsdfIn.specular = hair.specular;
    bsdfIn.scatter = hair.scatter;
    bsdfIn.backlit = hair.backlit;
    bsdfIn.medullaWeight = hair.medullaWeight;
    bsdfIn.medullaRoughness = hair.medullaRoughness;
    bsdfIn.shellDepth = hair.shellDepth;
    bsdfIn.ambientOcclusion = saturate(summary.ambientOcclusion);

    VividLightCluster cluster = VividLight::Cluster(pixelCoord, positionWS);
    VividLightingLoopContext lightLoop = VividLightingLoop::CreateFromCluster(cluster);

    // 1. Indirect Lighting (Lumen Diffuse GI / ProbeVolume / Sky + Reflections via cylinder normal V_perp)
    float3 cylNormal = VividComputeHairCylinderNormal(bsdfIn.tangentWS, viewDirectionWS, summary.normalWS);
    float3 macroGiNormal = SafeNormalize(lerp(summary.normalWS, cylNormal, 0.25f));
    float4 realtimeDiffuseGI = LoadVividRealtimeDiffuseGI(pixelCoord, summary.diffuseAlbedo);
    float3 diffuseIrradiance;
    if (realtimeDiffuseGI.a >= 1.0f)
        diffuseIrradiance = realtimeDiffuseGI.rgb;
    else if (VividHasDeferredExportFlag(summary.deferredExportHeader,
            VIVID_DEFERRED_EXPORT_FLAG_HAS_DIFFUSE_IRRADIANCE))
        diffuseIrradiance = summary.diffuseIrradiance;
    else if (VividHasProbeVolumeGI())
        diffuseIrradiance = SampleVividProbeVolume(positionWS,
            macroGiNormal, viewDirectionWS, 0xFFFFFFFFu, VividAllowUnoccludedSkyFallback());
    else
        diffuseIrradiance = VividAllowUnoccludedSkyFallback() ? VividSampleAmbientProbe(macroGiNormal) : 0.0f.xxx;
    if (realtimeDiffuseGI.a > 0.0f && realtimeDiffuseGI.a < 1.0f)
        diffuseIrradiance = lerp(diffuseIrradiance, realtimeDiffuseGI.rgb, realtimeDiffuseGI.a);

    float3 reflDir = GetSpecularDominantDir(
        cylNormal,
        reflect(-viewDirectionWS, cylNormal),
        bsdfIn.roughness,
        saturate(dot(cylNormal, viewDirectionWS)));
    float3 specRadiance = VividSampleSimpleSlabEnvironment(
        lightLoop,
        positionWS,
        cylNormal,
        reflDir,
        bsdfIn.roughness,
        LoadVividRealtimeRoughSpecular(pixelCoord),
        realtimeDiffuseGI.a,
        VividHasRealtimeRoughSpecular(),
        LoadVividRealtimeLumenReflections(pixelCoord),
        VividHasRealtimeLumenReflections());

    float f0 = VividHairF0FromSpecular(bsdfIn.specular);
    float sinThetaV = clamp(dot(bsdfIn.tangentWS, viewDirectionWS), -1.0f, 1.0f);
    float cosThetaV = sqrt(saturate(1.0f - sinThetaV * sinThetaV));
    float F_env = VividHairFresnelSchlick(f0, cosThetaV * 0.70710678f);
    // Multi-scattered fur/hair diffuse GI lifts shadowed albedo toward sqrt(baseColor) instead of darkening.
    float3 envDiffuseAlbedo = lerp(
        bsdfIn.baseColor,
        sqrt(max(bsdfIn.baseColor, 1e-4f.xxx)),
        0.35f * saturate(bsdfIn.scatter));
    envDiffuseAlbedo = lerp(envDiffuseAlbedo, bsdfIn.baseColor * 0.92f, saturate(bsdfIn.medullaWeight) * 0.35f);

    result.indirectDiffuseLighting = max(diffuseIrradiance, 0.0f.xxx) * envDiffuseAlbedo * (1.0f - F_env) * bsdfIn.ambientOcclusion;
    result.indirectSpecularLighting = max(specRadiance, 0.0f.xxx) * F_env * lerp(0.35f, 1.0f, bsdfIn.ambientOcclusion);
    result.diffuseLighting = result.indirectDiffuseLighting;
    result.specularLighting = result.indirectSpecularLighting;
    result.screenSpaceReflectionFGD = F_env.xxx;

    // 2. Direct Directional Lights (Marschner R/TT/TRT + Medulla + Dual Scattering shadow penetration)
    VividDirectionalLightRange dirLights = VividLight::Directionals();
    DirectionalLightData dirLight;
    uint dirIndex;
    [loop]
    while (dirLights.Next(dirLight, dirIndex))
    {
        float shadow = EvaluateDeferredDirectionalShadowAttenuation(pixelCoord, dirIndex, dirLight);
        float3 lightDir = SafeNormalize(dirLight.directionWS);
        float3 unshadowed = max(dirLight.color, 0.0f.xxx);

        // Macro-body horizon wrap: deep roots follow opaque skin N.L while outer fur tips
        // wrap softly around the silhouette and transmit backlit TT glow cleanly.
        float NdotL = dot(bsdfIn.geomNormalWS, lightDir);
        float skinWrap = saturate((NdotL + 0.35f) / 1.35f);
        float reflectionVis = lerp(saturate(NdotL), skinWrap, 0.40f + 0.45f * bsdfIn.shellDepth);
        float backlitVis = smoothstep(-0.65f, 0.25f, NdotL) * lerp(0.15f, 1.0f, bsdfIn.shellDepth);
        float dualVis = lerp(0.25f, 1.0f, skinWrap);

        VividHairFurBSDFResponse resp = VividEvaluateHairFurDirect(bsdfIn, viewDirectionWS, lightDir, shadow);
        float shadowSat = saturate(shadow);
        float3 directSpec = unshadowed * (resp.lobeR + resp.lobeTRT) * (shadowSat * reflectionVis);
        float3 directDiff = unshadowed * (
            (resp.lobeTT * backlitVis + resp.lobeMedulla * reflectionVis) * shadowSat
            + resp.lobeDualScatter * dualVis);
        result.specularLighting += directSpec;
        result.diffuseLighting += directDiff;
        diffuseBounce += directDiff;
    }

    // 3. Direct Punctual Lights
    VividDeferredLocalShadowContext localShadowCtx = CreateDeferredLocalShadowContext(pixelCoord, cluster);
    VividLocalLightRange punctuals = cluster.Punctuals();
    PunctualLightData light;
    uint punctualLightIndex;
    bool isShadowed;
    [loop]
    while (punctuals.NextPunctual(light, punctualLightIndex, isShadowed))
    {
        float3 direction;
        float4 distances;
        GetVividPunctualLightVectors(positionWS, light, direction, distances);
        if (distances.y <= VIVID_SIMPLE_SLAB_MIN_PUNCTUAL_DISTANCE_SQ)
            continue;
        float attenuation = VividPunctualLightAttenuationWithDistanceModification(
            light, positionWS - light.positionWS, distances);
        if (attenuation > 0.0f)
        {
            float localShadow = isShadowed ? EvaluateDeferredLocalShadowAttenuation(localShadowCtx, punctualLightIndex, light) : 1.0f;
            float shadowSat = saturate(localShadow);
            float NdotL = dot(bsdfIn.geomNormalWS, direction);
            float skinWrap = saturate((NdotL + 0.35f) / 1.35f);
            float reflectionVis = lerp(saturate(NdotL), skinWrap, 0.40f + 0.45f * bsdfIn.shellDepth);
            float backlitVis = smoothstep(-0.65f, 0.25f, NdotL) * lerp(0.15f, 1.0f, bsdfIn.shellDepth);
            float dualVis = lerp(0.25f, 1.0f, skinWrap);

            float3 radiance = max(light.color, 0.0f.xxx) * attenuation;
            VividHairFurBSDFResponse resp = VividEvaluateHairFurDirect(bsdfIn, viewDirectionWS, direction, localShadow);
            float3 directSpec = radiance * (resp.lobeR + resp.lobeTRT) * (shadowSat * reflectionVis);
            float3 directDiff = radiance * (
                (resp.lobeTT * backlitVis + resp.lobeMedulla * reflectionVis) * shadowSat
                + resp.lobeDualScatter * dualVis);
            result.specularLighting += directSpec;
            result.diffuseLighting += directDiff;
            diffuseBounce += directDiff;
        }
    }

    // 4. Direct Area Lights (representative direction + projected solid-angle energy)
    VividLocalLightRange areas = cluster.Areas();
    uint areaLightIndex;
    [loop]
    while (areas.NextSlot(areaLightIndex, isShadowed))
    {
        float areaShadow = isShadowed ? EvaluateDeferredAreaShadowAttenuation(localShadowCtx, areaLightIndex) : 1.0f;
        if (areaShadow <= 0.0f)
            continue;
        AreaLightData areaLight = VividLight::FetchArea(areaLightIndex);
        ApplyRectangularAreaLightBarnDoor(areaLight, positionWS);
        float intensity = EvaluateAreaLightIntensity(areaLight, positionWS);
        if (intensity <= 0.0f)
            continue;
        float3 toLight = areaLight.positionWS - positionWS;
        float distSq = max(dot(toLight, toLight), 1e-4f);
        float dist = sqrt(distSq);
        float3 lightDir = toLight / dist;
        float area = max(areaLight.width * areaLight.height, 1e-4f);
        float frontFacing = saturate(dot(areaLight.forwardWS, -lightDir));
        float solidAngle = saturate(area * frontFacing / (distSq + area * VIVID_HAIR_INV_PI));
        if (solidAngle > 1e-5f)
        {
            float NdotL = dot(bsdfIn.geomNormalWS, lightDir);
            float skinWrap = saturate((NdotL + 0.35f) / 1.35f);
            float reflectionVis = lerp(saturate(NdotL), skinWrap, 0.40f + 0.45f * bsdfIn.shellDepth);
            float backlitVis = smoothstep(-0.65f, 0.25f, NdotL) * lerp(0.15f, 1.0f, bsdfIn.shellDepth);
            float dualVis = lerp(0.25f, 1.0f, skinWrap);

            float3 radiance = max(areaLight.color, 0.0f.xxx) * (intensity * solidAngle * areaShadow);
            VividHairFurBSDFResponse resp = VividEvaluateHairFurDirect(bsdfIn, viewDirectionWS, lightDir, 1.0f);
            float3 directSpec = radiance * (resp.lobeR + resp.lobeTRT) * reflectionVis;
            float3 directDiff = radiance * (resp.lobeTT * backlitVis + resp.lobeMedulla * reflectionVis + resp.lobeDualScatter * dualVis);
            result.specularLighting += directSpec;
            result.diffuseLighting += directDiff;
            diffuseBounce += directDiff;
        }
    }

    return true;
}

bool TryEvaluateDeferredEyeLighting(
    VividSurfaceSummaryData summary,
    uint2 pixelCoord,
    float3 positionWS,
    out VividSimpleSlabDeferredLighting result,
    out float3 diffuseBounce)
{
    result = (VividSimpleSlabDeferredLighting)0;
    diffuseBounce = 0.0f.xxx;

    VividSubstrateEyeInputs eyeInputs;
    VividSubstratePixelHeader header;
    if (!VividTryLoadSubstrateEye(_SubstrateClosureBuffer, pixelCoord, eyeInputs, header))
        return false;

    eyeInputs.ambientOcclusion *= saturate(summary.ambientOcclusion);

    float3 viewDirectionWS = SafeNormalize(GetWorldSpaceCameraViewDir(positionWS));
    float3 corneaN = SafeNormalize(eyeInputs.corneaNormalWS);
    float3 irisN = SafeNormalize(eyeInputs.irisNormalWS);
    float3 irisPlaneN = SafeNormalize(eyeInputs.irisPlaneNormalWS);
    float irisMask = saturate(eyeInputs.irisMask);

    // Optional real-time Eye LookDev debug views (0 = Composite, 1 = CorneaNormal, 2 = IrisNormal,
    // 3 = IrisMask, 4 = CorneaCausticsOnly, 5 = ScleraSSSWeight)
    if (_VividEyeDebugMode == 1u)
    {
        result.diffuseLighting = corneaN * 0.5f + 0.5f;
        return true;
    }
    if (_VividEyeDebugMode == 2u)
    {
        result.diffuseLighting = irisN * 0.5f + 0.5f;
        return true;
    }
    if (_VividEyeDebugMode == 3u)
    {
        result.diffuseLighting = float3(irisMask, saturate(eyeInputs.irisShadow) * irisMask, 1.0f - irisMask);
        return true;
    }
    if (_VividEyeDebugMode == 5u)
    {
        float sssW = saturate((1.0f - irisMask) * eyeInputs.scleraSubsurfaceWeight);
        result.diffuseLighting = eyeInputs.scleraSubsurfaceColor * sssW;
        return true;
    }

    VividLightCluster cluster = VividLight::Cluster(pixelCoord, positionWS);
    VividLightingLoopContext lightLoop = VividLightingLoop::CreateFromCluster(cluster);

    // 1. Indirect Diffuse (Lumen GI / Probe Volume / Sky Ambient) + Indirect Cornea Specular (Lumen Reflections / Probes / Sky)
    bool realtimeOpenPbrDiffuse = false;
    #if defined(VIVID_REALTIME_DIFFUSE_GI)
        realtimeOpenPbrDiffuse = _RealtimeOpenPbrDiffuse != 0u;
    #endif
    float4 realtimeDiffuseGI = LoadVividRealtimeDiffuseGI(pixelCoord, eyeInputs.diffuseColor);
    float4 realtimeRoughSpecular = LoadVividRealtimeRoughSpecular(pixelCoord);
    bool hasRealtimeRoughSpecular = VividHasRealtimeRoughSpecular();
    float3 lumenReflections = LoadVividRealtimeLumenReflections(pixelCoord);
    bool hasLumenReflections = VividHasRealtimeLumenReflections();

    float3 diffuseNormal = SafeNormalize(lerp(corneaN, irisN, irisMask));
    float3 diffuseIrradiance = realtimeDiffuseGI.rgb;
    if (realtimeDiffuseGI.a < 1.0f)
    {
        bool allowAmbientFallback = VividAllowUnoccludedSkyFallback();
        float3 fallbackIrradiance = VividHasProbeVolumeGI()
            ? SampleVividProbeVolume(positionWS, diffuseNormal, viewDirectionWS, 0xFFFFFFFFu, allowAmbientFallback)
            : (allowAmbientFallback ? VividSampleAmbientProbe(diffuseNormal) : 0.0f.xxx);
        diffuseIrradiance = lerp(fallbackIrradiance, diffuseIrradiance, realtimeDiffuseGI.a);
    }

    float f0 = VividEyeDielectricF0(eyeInputs.corneaIor);
    float specRoughness = clamp(lerp(eyeInputs.scleraRoughness, eyeInputs.corneaRoughness, irisMask), 0.015f, 1.0f);
    float corneaNdotV = max(dot(corneaN, viewDirectionWS), 1e-4f);
    float F_env = VividEyeFresnelSchlick(corneaNdotV, f0) * lerp(1.0f, 0.45f, specRoughness);

    float3 reflDir = GetSpecularDominantDir(corneaN, reflect(-viewDirectionWS, corneaN), specRoughness, corneaNdotV);
    float3 envSpecRadiance = VividSampleSimpleSlabEnvironment(
        lightLoop, positionWS, corneaN, reflDir, specRoughness,
        realtimeRoughSpecular, realtimeDiffuseGI.a, hasRealtimeRoughSpecular,
        lumenReflections, hasLumenReflections);

    float ao = saturate(eyeInputs.ambientOcclusion);
    float irisAo = lerp(ao, ao * saturate(eyeInputs.irisShadow), irisMask);
    if (_VividEyeDebugMode != 4u)
    {
        result.indirectDiffuseLighting = max(diffuseIrradiance, 0.0f.xxx) * eyeInputs.diffuseColor * ((1.0f - F_env) * irisAo);
        result.indirectSpecularLighting = max(envSpecRadiance, 0.0f.xxx) * (F_env * lerp(0.55f, 1.0f, ao));
        result.diffuseLighting = result.indirectDiffuseLighting;
        result.specularLighting = result.indirectSpecularLighting;
        result.screenSpaceReflectionFGD = F_env.xxx;
    }

    float3 totalCaustics = 0.0f.xxx;

    // 2. Direct Directional Lights
    VividDirectionalLightRange dirLights = VividLight::Directionals();
    DirectionalLightData dirLight;
    uint dirIndex;
    [loop]
    while (dirLights.Next(dirLight, dirIndex))
    {
        float shadow = EvaluateDeferredDirectionalShadowAttenuation(pixelCoord, dirIndex, dirLight);
        if (shadow <= 0.0f)
            continue;
        float3 lightDir = SafeNormalize(dirLight.directionWS);
        float3 radiance = max(dirLight.color, 0.0f.xxx) * shadow;
        VividEyeBSDFResponse resp = VividEvaluateEyeDirect(eyeInputs, viewDirectionWS, lightDir);
        result.diffuseLighting += radiance * resp.diffuse * ao;
        result.specularLighting += radiance * resp.specular;
        diffuseBounce += radiance * resp.diffuse * ao;
        totalCaustics += radiance * resp.caustics * ao;
    }

    // 3. Direct Punctual Lights
    VividDeferredLocalShadowContext localShadowCtx = CreateDeferredLocalShadowContext(pixelCoord, cluster);
    VividLocalLightRange punctuals = cluster.Punctuals();
    PunctualLightData light;
    uint punctualLightIndex;
    bool isShadowed;
    [loop]
    while (punctuals.NextPunctual(light, punctualLightIndex, isShadowed))
    {
        float3 direction;
        float4 distances;
        GetVividPunctualLightVectors(positionWS, light, direction, distances);
        if (distances.y <= VIVID_SIMPLE_SLAB_MIN_PUNCTUAL_DISTANCE_SQ)
            continue;
        float attenuation = VividPunctualLightAttenuationWithDistanceModification(
            light, positionWS - light.positionWS, distances);
        if (attenuation <= 0.0f)
            continue;
        float localShadow = isShadowed ? EvaluateDeferredLocalShadowAttenuation(localShadowCtx, punctualLightIndex, light) : 1.0f;
        if (localShadow <= 0.0f)
            continue;

        float3 radiance = max(light.color, 0.0f.xxx) * (attenuation * localShadow);
        VividEyeBSDFResponse resp = VividEvaluateEyeDirect(eyeInputs, viewDirectionWS, direction);
        result.diffuseLighting += radiance * resp.diffuse * ao;
        result.specularLighting += radiance * resp.specular;
        diffuseBounce += radiance * resp.diffuse * ao;
        totalCaustics += radiance * resp.caustics * ao;
    }

    // 4. Direct Area Lights (exact LTC GGX wet-cornea studio catchlights + concave iris/caustic diffuse)
    VividLocalLightRange areas = cluster.Areas();
    uint areaLightIndex;
    [loop]
    while (areas.NextSlot(areaLightIndex, isShadowed))
    {
        float areaShadow = isShadowed ? EvaluateDeferredAreaShadowAttenuation(localShadowCtx, areaLightIndex) : 1.0f;
        if (areaShadow <= 0.0f)
            continue;
        AreaLightData areaLight = VividLight::FetchArea(areaLightIndex);
        ApplyRectangularAreaLightBarnDoor(areaLight, positionWS);
        float intensity = EvaluateAreaLightIntensity(areaLight, positionWS);
        if (intensity <= 0.0f)
            continue;

        float3 lightColor = max(areaLight.color, 0.0f.xxx) * (intensity * areaShadow);
        bool rectangle = areaLight.lightType == VIVID_AREA_LIGHT_TYPE_RECTANGLE;
        float halfW = areaLight.width * 0.5f;
        float halfH = areaLight.height * 0.5f;

        // 4a. Crisp LTC GGX cornea catchlight
        if (corneaNdotV > 1e-4f)
        {
            float3x3 corneaBasis = GetOrthoBasisViewNormal(viewDirectionWS, corneaN, corneaNdotV);
            float3 center = mul(corneaBasis, areaLight.positionWS - positionWS);
            float3 right = mul(corneaBasis, areaLight.rightWS);
            float3 up = mul(corneaBasis, areaLight.upWS);
            float3x3 specLtc = SampleLtcMatrix(specRoughness, corneaNdotV, VIVID_LTC_LIGHTING_MODEL_GGX);
            float4 specEval = EvaluateLTC_Area(rectangle, center, right, up, halfW, halfH, transpose(specLtc));
            result.specularLighting += lightColor * (specEval.rgb * specEval.a * f0 * 1.25f);
        }

        // 4b. Representative-direction concave iris + sclera diffuse & caustic crescent
        float3 toLight = areaLight.positionWS - positionWS;
        float distSq = max(dot(toLight, toLight), 1e-4f);
        float3 lightDir = toLight * rsqrt(distSq);
        float area = max(areaLight.width * max(areaLight.height, 0.05f), 1e-4f);
        float frontFacing = saturate(dot(areaLight.forwardWS, -lightDir));
        float solidAngle = saturate(area * frontFacing / (distSq + area * INV_PI));
        if (solidAngle > 1e-5f)
        {
            float3 areaIrradiance = lightColor * (solidAngle * PI);
            VividEyeBSDFResponse resp = VividEvaluateEyeDirect(eyeInputs, viewDirectionWS, lightDir);
            result.diffuseLighting += areaIrradiance * resp.diffuse * ao;
            diffuseBounce += areaIrradiance * resp.diffuse * ao;
            totalCaustics += areaIrradiance * resp.caustics * ao;
        }
    }

    if (_VividEyeDebugMode == 4u)
    {
        result.diffuseLighting = totalCaustics * 2.5f;
        result.specularLighting = 0.0f.xxx;
        result.indirectDiffuseLighting = 0.0f.xxx;
        result.indirectSpecularLighting = 0.0f.xxx;
    }

    return true;
}

// Compile-time tile tier specialization for DeferredLit compute kernels:
//   Tier 0 (VIVID_DEFERRED_TIER_0): FastSlab only (minimal VGPR footprint)
//   Tier 1 (VIVID_DEFERRED_TIER_1): FastSlab + OpenPBR Single Simple
//   Tier 2 (VIVID_DEFERRED_TIER_2): FastSlab + OpenPBR Single Simple/Complex (Coat/Fuzz/Aniso) + DualSlab
//   Tier 3 (default):               Full catch-all (Multi-Closure / Hair BCSDF / Eye BSDF / Error fallback)
#if defined(VIVID_DEFERRED_TIER_0)
    #define VIVID_DEFERRED_ENABLE_OPENPBR 0
    #define VIVID_DEFERRED_ENABLE_OPENPBR_V2 0
    #define VIVID_DEFERRED_ENABLE_SUBSTRATE_MULTI_CLOSURE 0
    #define VIVID_DEFERRED_ENABLE_SUBSTRATE_HAIR 0
    #define VIVID_DEFERRED_ENABLE_SUBSTRATE_EYE 0
    #define VIVID_DEFERRED_ENABLE_DUAL_SLAB 0
#elif defined(VIVID_DEFERRED_TIER_1)
    #define VIVID_DEFERRED_ENABLE_OPENPBR 1
    #define VIVID_DEFERRED_ENABLE_OPENPBR_V2 0
    #define VIVID_DEFERRED_ENABLE_SUBSTRATE_MULTI_CLOSURE 0
    #define VIVID_DEFERRED_ENABLE_SUBSTRATE_HAIR 0
    #define VIVID_DEFERRED_ENABLE_SUBSTRATE_EYE 0
    #define VIVID_DEFERRED_ENABLE_DUAL_SLAB 0
#elif defined(VIVID_DEFERRED_TIER_2)
    #define VIVID_DEFERRED_ENABLE_OPENPBR 1
    #define VIVID_DEFERRED_ENABLE_OPENPBR_V2 1
    #define VIVID_DEFERRED_ENABLE_SUBSTRATE_MULTI_CLOSURE 0
    #define VIVID_DEFERRED_ENABLE_SUBSTRATE_HAIR 0
    #define VIVID_DEFERRED_ENABLE_SUBSTRATE_EYE 0
    #define VIVID_DEFERRED_ENABLE_DUAL_SLAB 1
#else
    #define VIVID_DEFERRED_ENABLE_OPENPBR 1
    #define VIVID_DEFERRED_ENABLE_OPENPBR_V2 1
    #define VIVID_DEFERRED_ENABLE_SUBSTRATE_MULTI_CLOSURE 1
    #define VIVID_DEFERRED_ENABLE_SUBSTRATE_HAIR 1
    #define VIVID_DEFERRED_ENABLE_SUBSTRATE_EYE 1
    #define VIVID_DEFERRED_ENABLE_DUAL_SLAB 1
#endif

// Non-sky pixels only. Returns complete pre-exposed lighting (including emission).
// When _SubsurfaceSplitEnabled != 0 and the pixel has VIVID_SUBSTRATE_FEATURE_SUBSURFACE,
// splits pre-demodulated diffuse radiance into outSubsurfaceDiffuse (rgb = diff / sqrt(sssColor),
// a = positive linearViewZ in meters) and keeps crisp specular + remaining diffuse + emission in return value.
float3 VividEvaluateDeferredSurfacePixel(
    uint2 pixelCoord, float deviceDepth, out float4 debugLighting, out float3 bounceSource,
    out float4 outSubsurfaceDiffuse)
{
    debugLighting = 0.0;
    outSubsurfaceDiffuse = 0.0;
    VividSurfaceSummaryData summary = LoadVividSurfaceSummary(pixelCoord);
    bounceSource = max(summary.emissive, 0.0);
    float3 emission = VividApplyPreExposure(bounceSource);
    uint deferredExportClass = VividGetDeferredExportClass(
        summary.deferredExportHeader);
    // Empty/Unlit need no BSDF resources. Reserved lit classes are not silently
    // treated as Unlit. Native OpenPBR has its own payload and resource gate.
    if (deferredExportClass == VIVID_DEFERRED_EXPORT_CLASS_EMPTY
        || deferredExportClass == VIVID_DEFERRED_EXPORT_CLASS_UNLIT)
        return emission;

    bool supportedClass = deferredExportClass == VIVID_DEFERRED_EXPORT_CLASS_FAST_SLAB;
    #if VIVID_DEFERRED_ENABLE_OPENPBR
        supportedClass = supportedClass || deferredExportClass == VIVID_DEFERRED_EXPORT_CLASS_OPENPBR_OPAQUE;
    #endif
    #if VIVID_DEFERRED_ENABLE_DUAL_SLAB
        supportedClass = supportedClass || deferredExportClass == VIVID_DEFERRED_EXPORT_CLASS_DUAL_SLAB;
    #endif
    if (!supportedClass)
    {
        debugLighting = float4(1.0, 0.0, 1.0, 1.0);
        return VividApplyPreExposure(float3(1.0, 0.0, 1.0));
    }

    if (deferredExportClass != VIVID_DEFERRED_EXPORT_CLASS_OPENPBR_OPAQUE
        && _VividSlabLutReady == 0u)
    {
        debugLighting = float4(1.0, 0.0, 1.0, 1.0);
        return VividApplyPreExposure(float3(1.0, 0.0, 1.0));
    }

    summary.ambientOcclusion *= saturate(SampleGTAO(pixelCoord));

    float2 uv = (float2(pixelCoord) + 0.5) * _ScreenSize.zw;
    float3 positionWS = ComputeWorldSpacePosition(uv, deviceDepth, UNITY_MATRIX_I_VP);
    VividSimpleSlabDeferredLighting lightLoopOutput;
    float3 nativeDiffuseBounce = 0.0;
    bool canSplitScreenSpaceSSS = false;
    #if VIVID_DEFERRED_ENABLE_OPENPBR && VIVID_DEFERRED_ENABLE_DUAL_SLAB
    UNITY_BRANCH
    if (deferredExportClass == VIVID_DEFERRED_EXPORT_CLASS_OPENPBR_OPAQUE)
    {
        bool evaluatedOpenPbr = false;
        #if VIVID_DEFERRED_ENABLE_OPENPBR_V2
        if (_SubstrateClosureBufferEnabled != 0u)
        {
            VividSubstratePixelHeader subHeader = VividUnpackSubstratePixelHeader(
                _SubstrateClosureBuffer.Load(int4(pixelCoord, 0, 0)));
            canSplitScreenSpaceSSS = (subHeader.featureMask & VIVID_SUBSTRATE_FEATURE_SUBSURFACE) != 0u
                && (subHeader.flags & VIVID_SUBSTRATE_FLAG_THIN_WALLED) == 0u;
            if (subHeader.mode == VIVID_SUBSTRATE_MODE_SINGLE_COMPLEX)
            {
                evaluatedOpenPbr = TryEvaluateDeferredOpenPBRV2Lighting(
                    summary, pixelCoord, positionWS, lightLoopOutput, nativeDiffuseBounce);
            }
            #if VIVID_DEFERRED_ENABLE_SUBSTRATE_MULTI_CLOSURE
            else if (subHeader.mode == VIVID_SUBSTRATE_MODE_MULTI_CLOSURE)
            {
                evaluatedOpenPbr = TryEvaluateDeferredSubstrateMultiClosureLighting(
                    summary, pixelCoord, positionWS, lightLoopOutput, nativeDiffuseBounce);
            }
            #endif
            #if VIVID_DEFERRED_ENABLE_SUBSTRATE_HAIR
            else if (subHeader.mode == VIVID_SUBSTRATE_MODE_HAIR)
            {
                evaluatedOpenPbr = TryEvaluateDeferredHairLighting(
                    summary, pixelCoord, positionWS, lightLoopOutput, nativeDiffuseBounce);
            }
            #endif
            #if VIVID_DEFERRED_ENABLE_SUBSTRATE_EYE
            else if (subHeader.mode == VIVID_SUBSTRATE_MODE_EYE)
            {
                evaluatedOpenPbr = TryEvaluateDeferredEyeLighting(
                    summary, pixelCoord, positionWS, lightLoopOutput, nativeDiffuseBounce);
            }
            #endif
            else
            {
                evaluatedOpenPbr = TryEvaluateDeferredOpenPBROpaqueLighting(
                    summary, pixelCoord, positionWS, lightLoopOutput, nativeDiffuseBounce);
            }
        }
        else
        #endif
        {
            evaluatedOpenPbr = TryEvaluateDeferredOpenPBROpaqueLighting(
                summary, pixelCoord, positionWS, lightLoopOutput, nativeDiffuseBounce);
        }
        if (!evaluatedOpenPbr)
        {
            debugLighting = float4(1.0, 0.0, 1.0, 1.0);
            return VividApplyPreExposure(float3(1.0, 0.0, 1.0));
        }
    }
    else if (deferredExportClass == VIVID_DEFERRED_EXPORT_CLASS_DUAL_SLAB)
    {
        VividDualSlabLayerData topLayer;
        if (!TryLoadVividDualSlabLayerData(pixelCoord, topLayer))
        {
            debugLighting = float4(1.0, 0.0, 1.0, 1.0);
            return VividApplyPreExposure(float3(1.0, 0.0, 1.0));
        }
        lightLoopOutput = EvaluateDeferredDualSlabLighting(
            summary,
            topLayer,
            pixelCoord,
            positionWS);
    }
    else
    {
        lightLoopOutput = EvaluateDeferredFastSlabLighting(
            summary,
            pixelCoord,
            positionWS);
    }
    #elif VIVID_DEFERRED_ENABLE_OPENPBR
    UNITY_BRANCH
    if (deferredExportClass == VIVID_DEFERRED_EXPORT_CLASS_OPENPBR_OPAQUE)
    {
        if (!TryEvaluateDeferredOpenPBROpaqueLighting(summary, pixelCoord, positionWS,
                lightLoopOutput, nativeDiffuseBounce))
        {
            debugLighting = float4(1.0, 0.0, 1.0, 1.0);
            return VividApplyPreExposure(float3(1.0, 0.0, 1.0));
        }
    }
    else
    {
        lightLoopOutput = EvaluateDeferredFastSlabLighting(
            summary,
            pixelCoord,
            positionWS);
    }
    #else
    lightLoopOutput = EvaluateDeferredFastSlabLighting(
        summary,
        pixelCoord,
        positionWS);
    #endif
    bounceSource += deferredExportClass == VIVID_DEFERRED_EXPORT_CLASS_OPENPBR_OPAQUE
        ? nativeDiffuseBounce
        : max(lightLoopOutput.diffuseLighting - lightLoopOutput.indirectDiffuseLighting, 0.0);
    float3 diffuseLighting = VividApplyPreExposure(max(lightLoopOutput.diffuseLighting, 0.0));
    float specularVisibility = VividBentSpecularVisibility(pixelCoord, summary.normalWS,
        SafeNormalize(GetWorldSpaceCameraViewDir(positionWS)), summary.perceptualRoughness);
    float3 specularLighting = VividApplyPreExposure(max(lightLoopOutput.specularLighting
        - (1.0 - specularVisibility) * lightLoopOutput.indirectSpecularLighting, 0.0));
    float4 screenSpaceReflection = LoadScreenSpaceReflection(pixelCoord, summary);
    float reflectionWeight = screenSpaceReflection.a;
    float3 preExposedReplaceableSpecular = VividApplyPreExposure(max(lightLoopOutput.screenSpaceReplaceableSpecularLighting, 0.0));
    specularLighting = max(specularLighting - preExposedReplaceableSpecular * (reflectionWeight * specularVisibility), 0.0)
        + screenSpaceReflection.rgb * lightLoopOutput.screenSpaceReflectionFGD * reflectionWeight;
    float3 lighting = diffuseLighting + specularLighting;
    #if VIVID_DEFERRED_ENABLE_OPENPBR_V2
    [branch]
    if (canSplitScreenSpaceSSS && _SubsurfaceSplitEnabled != 0u && _SubstrateClosureBufferEnabled != 0u && _VividEyeDebugMode == 0u)
    {
        VividSubstrateSubsurfaceData sssData;
        if (VividTryLoadSubstrateSubsurfaceData(_SubstrateClosureBuffer, pixelCoord, sssData))
        {
            float sssWeight = saturate(sssData.weight);
            float3 sssDiffuse = diffuseLighting * sssWeight;
            float3 sqrtAlbedo = sqrt(max(sssData.color, 0.01f.xxx));
            float linearViewZ = max(-TransformWorldToView(positionWS).z, 1e-4f);
            outSubsurfaceDiffuse = float4(min(sssDiffuse / sqrtAlbedo, 65000.0f.xxx), linearViewZ);
            lighting = diffuseLighting * (1.0f - sssWeight) + specularLighting;
        }
    }
    #endif
    float3 indirectLighting = VividApplyPreExposure(max(
        lightLoopOutput.indirectDiffuseLighting + lightLoopOutput.indirectSpecularLighting * specularVisibility, 0.0));
    debugLighting = float4(indirectLighting, reflectionWeight);
    return emission + lighting;
}

float3 VividEvaluateDeferredSurfacePixel(
    uint2 pixelCoord, float deviceDepth, out float4 debugLighting, out float3 bounceSource)
{
    float4 unusedSubsurfaceDiffuse;
    return VividEvaluateDeferredSurfacePixel(
        pixelCoord, deviceDepth, debugLighting, bounceSource, unusedSubsurfaceDiffuse);
}

float3 VividEvaluateDeferredSurfacePixel(uint2 pixelCoord, float deviceDepth, out float4 debugLighting)
{
    float3 unusedBounceSource;
    float4 unusedSubsurfaceDiffuse;
    return VividEvaluateDeferredSurfacePixel(
        pixelCoord, deviceDepth, debugLighting, unusedBounceSource, unusedSubsurfaceDiffuse);
}

#endif
