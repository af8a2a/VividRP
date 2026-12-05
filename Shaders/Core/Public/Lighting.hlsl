#ifndef VIVIDRP_LIGHTING_INCLUDED
#define VIVIDRP_LIGHTING_INCLUDED

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Input.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividLightGridCommon.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/GeometricTools.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/ImageBasedLighting.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"

#define VIVID_PUNCTUAL_LIGHT_TYPE_POINT 0u
#define VIVID_PUNCTUAL_LIGHT_TYPE_SPOT  1u
#define VIVID_PUNCTUAL_LIGHT_TYPE_PROJECTOR_BOX 2u
#define VIVID_AREA_LIGHT_TYPE_TUBE      0u
#define VIVID_AREA_LIGHT_TYPE_RECTANGLE 1u

struct DirectionalLightData
{
    float3 directionWS;
    float shadowStrength;
    float3 color;
    uint renderingLayerMask;
    float volumetricDimmer;
    float volumetricShadowDimmer;
    float volumetricFadeDistance;
    uint affectVolumetric;
    float angularDiameter;
    float3 padding;
};

struct PunctualLightData
{
    float3 positionWS;
    float range;
    float3 color;
    uint lightType;
    float3 directionWS;
    float angleScale;
    float3 rightWS;
    float angleOffset;
    float3 upWS;
    float shapeRadiusSquared;
    float2 projectorSize;
    float rangeAttenuationScale;
    float rangeAttenuationBias;
    float shadowStrength;
    uint renderingLayerMask;
    float volumetricDimmer;
    float volumetricShadowDimmer;
    float volumetricFadeDistance;
    uint affectVolumetric;
    float padding0;
    float padding1;
};

struct AreaLightData
{
    float3 positionWS;
    float rangeAttenuationScale;
    float3 color;
    uint lightType;
    float3 forwardWS;
    float rangeAttenuationBias;
    float3 rightWS;
    float width;
    float3 upWS;
    float height;
    uint renderingLayerMask;
    float range;
    float cosBarnDoorAngle;
    float barnDoorLength;
    float volumetricDimmer;
    float volumetricShadowDimmer;
    float volumetricFadeDistance;
    uint affectVolumetric;
};

struct ReflectionProbeData
{
    float3 positionWS;
    float blendDistance;
    float3 extents;
    uint isBoxProjection;
    float3 rightWS;
    float importance;
    float3 upWS;
    float weight;
    float3 forwardWS;
    float padding0;
    float3 capturePositionWS;
    float padding1;
    float4 hdrData;
    float4 atlasScaleOffset;
    float4 atlasIndexAndSlice;
    float3 blendDistancePositive;
    float multiplier;
    float3 blendDistanceNegative;
    uint isProjectionInfinite;
    float3 boxSideFadePositive;
    float rangeCompressionFactor;
    float3 boxSideFadeNegative;
    float padding2;
    float3 proxyPositionWS;
    float padding3;
    float3 proxyExtents;
    float padding4;
};

StructuredBuffer<DirectionalLightData> _DirectionalLights;
StructuredBuffer<VividLocalLightShadingGpuData> _VividLocalLightShadingData;
StructuredBuffer<uint> _VisibleLocalLightSlots;
StructuredBuffer<ReflectionProbeData> _ReflectionProbes;
TEXTURE2D_ARRAY(_ReflectionAtlas);
SAMPLER(sampler_ReflectionAtlas);
float4 _ReflectionAtlasCubeData;
uint _ReflectionAtlasMipCount;
uint _ReflectionAtlasSliceCount;
uint _DirectionalLightCount;
uint _ReflectionProbeCount;
uint _VividLocalLightTotalCapacity;
uint _VividLocalLightDynamicBaseSlot;
uint _VisibleLocalLightCount;
int _MainDirectionalLightIndex;

bool HasDirectionalLights()
{
    return _DirectionalLightCount > 0;
}

bool IsDirectionalLightIndexValid(int lightIndex)
{
    return lightIndex >= 0 && lightIndex < (int)_DirectionalLightCount;
}

DirectionalLightData GetDirectionalLight(int lightIndex)
{
    return _DirectionalLights[lightIndex];
}

VividLocalLightShadingGpuData GetLocalLightShadingData(uint localLightSlot)
{
    return _VividLocalLightShadingData[localLightSlot];
}

PunctualLightData UnpackPunctualLightData(VividLocalLightShadingGpuData src)
{
    PunctualLightData dst = (PunctualLightData)0;
    uint kind = VividGetLocalLightKind(src.typeAndFlags);
    dst.positionWS = src.positionWS;
    dst.range = src.range;
    dst.color = src.color;
    dst.lightType = kind;
    dst.directionWS = src.directionWS;

    if (kind == VIVID_LOCAL_LIGHT_KIND_SPOT)
    {
        dst.angleScale = src.shapeParams.z;
        dst.angleOffset = src.shapeParams.w;
        dst.shapeRadiusSquared = src.shapeParams.y;
        dst.rightWS = src.rightWS * src.spotConeAxisScale;
        dst.upWS = src.upWS * src.spotConeAxisScale;
        dst.projectorSize = float2(0.0, 0.0);
    }
    else if (kind == VIVID_LOCAL_LIGHT_KIND_BOX)
    {
        dst.angleScale = 0.0;
        dst.angleOffset = 1.0;
        dst.shapeRadiusSquared = 0.0;
        dst.rightWS = src.rightWS * src.shapeParams.z;
        dst.upWS = src.upWS * src.shapeParams.w;
        dst.projectorSize = src.shapeParams.xy;
    }
    else
    {
        dst.angleScale = 0.0;
        dst.angleOffset = 1.0;
        dst.shapeRadiusSquared = src.shapeParams.y;
        dst.rightWS = src.rightWS;
        dst.upWS = src.upWS;
        dst.projectorSize = float2(0.0, 0.0);
    }

    dst.rangeAttenuationScale = src.rangeAttenuationScale;
    dst.rangeAttenuationBias = src.rangeAttenuationBias;
    dst.shadowStrength = src.shadowStrength;
    dst.renderingLayerMask = src.renderingLayerMask;
    dst.volumetricDimmer = src.volumetricDimmer;
    dst.volumetricShadowDimmer = src.volumetricShadowDimmer;
    dst.volumetricFadeDistance = src.volumetricFadeDistance;
    dst.affectVolumetric = (src.typeAndFlags & VIVID_LOCAL_LIGHT_FLAG_AFFECT_VOLUMETRIC) != 0u ? 1u : 0u;
    return dst;
}

AreaLightData UnpackAreaLightData(VividLocalLightShadingGpuData src)
{
    AreaLightData dst = (AreaLightData)0;
    uint kind = VividGetLocalLightKind(src.typeAndFlags);
    dst.positionWS = src.positionWS;
    dst.rangeAttenuationScale = src.rangeAttenuationScale;
    dst.color = src.color;
    dst.lightType = (kind == VIVID_LOCAL_LIGHT_KIND_TUBE) ? VIVID_AREA_LIGHT_TYPE_TUBE : VIVID_AREA_LIGHT_TYPE_RECTANGLE;
    dst.forwardWS = src.directionWS;
    dst.rangeAttenuationBias = src.rangeAttenuationBias;
    dst.rightWS = src.rightWS;
    dst.width = src.shapeParams.x;
    dst.upWS = src.upWS;
    dst.height = (kind == VIVID_LOCAL_LIGHT_KIND_TUBE) ? 0.0 : src.shapeParams.y;
    dst.renderingLayerMask = src.renderingLayerMask;
    dst.range = src.range;
    dst.cosBarnDoorAngle = (kind == VIVID_LOCAL_LIGHT_KIND_RECT) ? src.shapeParams.z : 0.0;
    dst.barnDoorLength = (kind == VIVID_LOCAL_LIGHT_KIND_RECT) ? src.shapeParams.w : 0.0;
    dst.volumetricDimmer = src.volumetricDimmer;
    dst.volumetricShadowDimmer = src.volumetricShadowDimmer;
    dst.volumetricFadeDistance = src.volumetricFadeDistance;
    dst.affectVolumetric = (src.typeAndFlags & VIVID_LOCAL_LIGHT_FLAG_AFFECT_VOLUMETRIC) != 0u ? 1u : 0u;
    return dst;
}

PunctualLightData GetPunctualLight(int localLightSlot)
{
    return UnpackPunctualLightData(_VividLocalLightShadingData[(uint)localLightSlot]);
}

AreaLightData GetAreaLight(int localLightSlot)
{
    return UnpackAreaLightData(_VividLocalLightShadingData[(uint)localLightSlot]);
}

ReflectionProbeData GetReflectionProbe(int lightIndex)
{
    return _ReflectionProbes[lightIndex];
}

bool IsReflectionProbeAtlasAvailable()
{
    return _ReflectionAtlasMipCount > 0u && _ReflectionAtlasSliceCount > 0u;
}

int GetReflectionProbeAtlasFetchIndex(ReflectionProbeData probe)
{
    return (int)probe.atlasIndexAndSlice.x;
}

int GetReflectionProbeAtlasSlice(ReflectionProbeData probe)
{
    return (int)probe.atlasIndexAndSlice.y;
}

bool IsReflectionProbeAtlasEntryValid(ReflectionProbeData probe)
{
    return IsReflectionProbeAtlasAvailable()
        && GetReflectionProbeAtlasFetchIndex(probe) >= 0
        && GetReflectionProbeAtlasSlice(probe) >= 0
        && probe.atlasScaleOffset.x > 0.0
        && probe.atlasScaleOffset.y > 0.0;
}

float3 WorldToReflectionProbeLocalPosition(ReflectionProbeData probe, float3 positionWS, float3 centerWS)
{
    float3 offsetWS = positionWS - centerWS;
    return float3(
        dot(offsetWS, probe.rightWS),
        dot(offsetWS, probe.upWS),
        dot(offsetWS, probe.forwardWS));
}

float3 WorldToReflectionProbeLocalPosition(ReflectionProbeData probe, float3 positionWS)
{
    return WorldToReflectionProbeLocalPosition(probe, positionWS, probe.positionWS);
}

float3 WorldToReflectionProbeLocalDirection(ReflectionProbeData probe, float3 directionWS)
{
    return float3(
        dot(directionWS, probe.rightWS),
        dot(directionWS, probe.upWS),
        dot(directionWS, probe.forwardWS));
}

float3 ReflectionProbeLocalToWorldDirection(ReflectionProbeData probe, float3 directionLS)
{
    return directionLS.x * probe.rightWS
        + directionLS.y * probe.upWS
        + directionLS.z * probe.forwardWS;
}

float EvaluateReflectionProbeInfluenceWeight(
    ReflectionProbeData probe,
    float3 positionWS,
    float3 normalWS,
    float3 reflectionDirectionWS)
{
    float3 positionLS = WorldToReflectionProbeLocalPosition(probe, positionWS);
    float3 negativeDistance = probe.extents + positionLS;
    float3 positiveDistance = probe.extents - positionLS;
    float insideWeight = all(negativeDistance >= 0.0) && all(positiveDistance >= 0.0) ? 1.0 : 0.0;
    float3 blendPositive = max(probe.blendDistancePositive, float3(0.0, 0.0, 0.0));
    float3 blendNegative = max(probe.blendDistanceNegative, float3(0.0, 0.0, 0.0));
    float3 positiveFalloff = positiveDistance / max(blendPositive, float3(0.0001, 0.0001, 0.0001));
    float3 negativeFalloff = negativeDistance / max(blendNegative, float3(0.0001, 0.0001, 0.0001));
    float influenceFalloff = min(
        min(min(negativeFalloff.x, negativeFalloff.y), negativeFalloff.z),
        min(min(positiveFalloff.x, positiveFalloff.y), positiveFalloff.z));
    float faceWeight = saturate(influenceFalloff) * insideWeight;

    float3 directionLS = SafeNormalize(WorldToReflectionProbeLocalDirection(probe, reflectionDirectionWS));
    float3 faceFade = saturate((4.0 * directionLS - 1.0) * probe.boxSideFadePositive)
        + saturate((-4.0 * directionLS - 1.0) * probe.boxSideFadeNegative);
    faceWeight *= saturate(faceFade.x + faceFade.y + faceFade.z);

    return Smoothstep01(faceWeight) * saturate(probe.weight);
}

float3 ProjectReflectionProbeDirection(ReflectionProbeData probe, float3 positionWS, float3 reflectionDirectionWS)
{
    float3 directionWS = SafeNormalize(reflectionDirectionWS);
    if (probe.isBoxProjection == 0u || probe.isProjectionInfinite != 0u)
        return directionWS;

    float3 proxyExtents = max(probe.proxyExtents, float3(0.0001, 0.0001, 0.0001));
    float3 positionLS = WorldToReflectionProbeLocalPosition(probe, positionWS, probe.proxyPositionWS);
    float3 directionLS = SafeNormalize(WorldToReflectionProbeLocalDirection(probe, directionWS));
    float projectionDistance = IntersectRayAABBSimple(positionLS, directionLS, -proxyExtents, proxyExtents);

    if (projectionDistance <= 0.0 || IsNaN(projectionDistance))
        return directionWS;

    float3 hitLS = positionLS + projectionDistance * directionLS;
    float3 hitWS = probe.proxyPositionWS + ReflectionProbeLocalToWorldDirection(probe, hitLS);
    return hitWS - probe.capturePositionWS;
}

float GetReflectionProbeAtlasMipLevel(float perceptualRoughness)
{
    uint maxMipLevel = _ReflectionAtlasMipCount > 0u ? _ReflectionAtlasMipCount - 1u : 0u;
    return clamp(
        PerceptualRoughnessToMipmapLevel(saturate(perceptualRoughness), maxMipLevel),
        0.0,
        (float)maxMipLevel);
}

float2 GetReflectionProbeAtlasCoords(ReflectionProbeData probe, float3 directionWS, float mipLevel)
{
    float2 uv = saturate(PackNormalOctQuadEncode(SafeNormalize(directionWS)) * 0.5 + 0.5);
    float2 padding = _ReflectionAtlasCubeData.xy;
    padding *= exp2(max(mipLevel - _ReflectionAtlasCubeData.z, 0.0));

    float2 size = max(probe.atlasScaleOffset.xy - padding, float2(0.0, 0.0));
    float2 offset = probe.atlasScaleOffset.zw + 0.5 * padding;
    return saturate(uv * size + offset);
}

float4 SampleReflectionProbeAtlas(ReflectionProbeData probe, float3 directionWS, float perceptualRoughness)
{
    if (!IsReflectionProbeAtlasEntryValid(probe))
        return float4(0.0, 0.0, 0.0, 0.0);

    float mipLevel = GetReflectionProbeAtlasMipLevel(perceptualRoughness);
    float2 atlasUV = GetReflectionProbeAtlasCoords(probe, directionWS, mipLevel);
    int sliceIndex = clamp(GetReflectionProbeAtlasSlice(probe), 0, (int)_ReflectionAtlasSliceCount - 1);
    float4 color = SAMPLE_TEXTURE2D_ARRAY_LOD(_ReflectionAtlas, sampler_ReflectionAtlas, atlasUV, sliceIndex, mipLevel);
    color.rgb = ClampToFloat16Max(max(color.rgb, 0.0));
    color.a = 1.0;
    return color;
}

bool TryEvaluateReflectionProbeData(
    ReflectionProbeData probe,
    float3 positionWS,
    float3 normalWS,
    float3 reflectionDirectionWS,
    float perceptualRoughness,
    out float3 radiance,
    out float weight)
{
    radiance = 0.0;
    weight = 0.0;

    if (!IsReflectionProbeAtlasEntryValid(probe))
        return false;

    weight = EvaluateReflectionProbeInfluenceWeight(probe, positionWS, normalWS, reflectionDirectionWS);
    if (weight <= 0.0)
        return false;

    float3 atlasDirectionWS = ProjectReflectionProbeDirection(probe, positionWS, reflectionDirectionWS);
    float4 sample = SampleReflectionProbeAtlas(probe, atlasDirectionWS, perceptualRoughness);
    radiance = sample.rgb * max(probe.multiplier, 0.0);
    return true;
}

DirectionalLightData GetDirectionalLightDefault()
{
    DirectionalLightData light;
    light.directionWS = float3(0.0, 1.0, 0.0);
    light.shadowStrength = 0.0;
    light.color = 0.0;
    light.renderingLayerMask = 0u;
    light.volumetricDimmer = 0.0;
    light.volumetricShadowDimmer = 0.0;
    light.volumetricFadeDistance = 0.0;
    light.affectVolumetric = 0u;
    light.angularDiameter = 0.0;
    light.padding = 0.0;
    return light;
}

bool TryGetMainDirectionalLight(out DirectionalLightData light)
{
    if (IsDirectionalLightIndexValid(_MainDirectionalLightIndex))
    {
        light = GetDirectionalLight(_MainDirectionalLightIndex);
        return true;
    }

    light = GetDirectionalLightDefault();
    return false;
}

#endif
