using Unity.Mathematics;
using UnityEngine;

namespace VividRP.Runtime.Lighting
{
    /// <summary>
    /// Burst-compatible pure math packer translating light authoring parameters or transform matrices
    /// into VividLightScene's 64B CullGpuData, 128B ShadingGpuData, 48B CullRecord, and 24B ShadowMeta.
    /// Shared by Zone A (scene lights) and Zone B (particle/transient lights).
    /// </summary>
    internal static class VividLocalLightPacker
    {
        private const float MinRange = 0.001f;
        private const float MinAngleRange = 0.001f;
        private const float MaxHalfSpotDegrees = 89.0f;

        internal static bool TryMapLocalLightKind(LightType lightType, out VividLocalLightKind kind)
        {
            switch (lightType)
            {
                case LightType.Point:
                    kind = VividLocalLightKind.Point;
                    return true;
                case LightType.Spot:
                    kind = VividLocalLightKind.Spot;
                    return true;
                case LightType.Box:
                    kind = VividLocalLightKind.Box;
                    return true;
                case LightType.Tube:
                    kind = VividLocalLightKind.Tube;
                    return true;
                case LightType.Rectangle:
                    kind = VividLocalLightKind.Rect;
                    return true;
                default:
                    kind = default;
                    return false;
            }
        }

        internal static bool IsLocalLightGeometricallyValid(VividLocalLightKind kind, float range, float2 areaSize)
        {
            if (range <= 0.0f)
                return false;

            return kind switch
            {
                VividLocalLightKind.Point => true,
                VividLocalLightKind.Spot => true,
                VividLocalLightKind.Box => areaSize.x > 0.0f && areaSize.y > 0.0f,
                VividLocalLightKind.Rect => areaSize.x > 0.0f && areaSize.y > 0.0f,
                VividLocalLightKind.Tube => areaSize.x > 0.0f,
                _ => false,
            };
        }

        internal static bool IsReGIRKindSupported(VividLocalLightKind kind)
        {
            return kind == VividLocalLightKind.Point
                || kind == VividLocalLightKind.Spot
                || kind == VividLocalLightKind.Tube
                || kind == VividLocalLightKind.Rect;
        }

        internal static void ExtractOrthonormalBasis(
            float4x4 localToWorld,
            out float3 positionWS,
            out float3 rightWS,
            out float3 upWS,
            out float3 forwardWS,
            out float4 rotationWS)
        {
            positionWS = localToWorld.c3.xyz;
            forwardWS = NormalizeSafe(localToWorld.c2.xyz, new float3(0.0f, 0.0f, 1.0f));
            float3 rawUp = NormalizeSafe(localToWorld.c1.xyz, new float3(0.0f, 1.0f, 0.0f));
            if (math.abs(math.dot(forwardWS, rawUp)) > 0.999f)
                rawUp = math.abs(forwardWS.y) < 0.99f ? new float3(0.0f, 1.0f, 0.0f) : new float3(1.0f, 0.0f, 0.0f);

            // Guarantee a right-handed orthonormal basis even when a Transform has negative/non-uniform scale.
            rightWS = NormalizeSafe(math.cross(rawUp, forwardWS), new float3(1.0f, 0.0f, 0.0f));
            upWS = NormalizeSafe(math.cross(forwardWS, rightWS), new float3(0.0f, 1.0f, 0.0f));
            quaternion q = new quaternion(new float3x3(rightWS, upWS, forwardWS));
            q = math.normalizesafe(q, quaternion.identity);
            rotationWS = q.value;
        }

        internal static void ExtractBasisFromQuaternion(
            quaternion rotation,
            out float3 rightWS,
            out float3 upWS,
            out float3 forwardWS,
            out float4 normalizedRotationWS)
        {
            quaternion q = math.normalizesafe(rotation, quaternion.identity);
            float3x3 basis = new float3x3(q);
            rightWS = basis.c0;
            upWS = basis.c1;
            forwardWS = basis.c2;
            normalizedRotationWS = q.value;
        }

        internal static void PackLocalLight(
            int stableSlotIndex,
            ulong lightEntityId,
            VividLocalLightKind kind,
            float3 positionWS,
            float3 rightWS,
            float3 upWS,
            float3 forwardWS,
            float4 rotationWS,
            float range,
            float3 linearColor,
            float spotAngleDegrees,
            float innerSpotAngleDegrees,
            float2 areaSize,
            float shapeRadius,
            float barnDoorAngleDegrees,
            float barnDoorLength,
            float shadowStrength,
            bool castShadows,
            bool affectVolumetric,
            float volumetricDimmer,
            float volumetricShadowDimmer,
            float volumetricFadeDistance,
            uint renderingLayerMask,
            float indirectMultiplier,
            int sceneHandle,
            int cullingMask,
            bool isDynamicZone,
            bool isPreviewScene,
            out VividLocalLightCullGpuData cullGpuData,
            out VividLocalLightShadingGpuData shadingGpuData,
            out VividLocalLightCullRecord cullRecord,
            out VividLocalLightShadowMeta shadowMeta)
        {
            float safeRange = math.max(range, MinRange);
            float safeShapeRadius = math.max(shapeRadius, 0.0f);
            float width = math.max(areaSize.x, 0.0f);
            float height = kind == VividLocalLightKind.Tube ? 0.0f : math.max(areaSize.y, 0.0f);
            float clampedShadowStrength = castShadows ? math.saturate(shadowStrength) : 0.0f;
            bool effectiveCastShadows = castShadows && clampedShadowStrength > 0.0f && kind != VividLocalLightKind.Box;

            float effVolDimmer = affectVolumetric ? math.clamp(volumetricDimmer, 0.0f, VividAdditionalLightData.MaxVolumetricDimmer) : 0.0f;
            float effVolShadowDimmer = affectVolumetric ? math.saturate(volumetricShadowDimmer) : 0.0f;
            float effVolFade = math.max(volumetricFadeDistance, 0.0f);
            bool effectiveAffectVolumetric = affectVolumetric && effVolDimmer > 0.0f;

            bool reGIREligible = IsReGIRKindSupported(kind) && range > 0.0f;
            uint typeAndFlags = VividLocalLightFlagUtility.PackTypeAndFlags(
                kind,
                active: true,
                affectVolumetric: effectiveAffectVolumetric,
                castShadows: effectiveCastShadows,
                isDynamicZone: isDynamicZone,
                reGIREligible: reGIREligible,
                isPreviewScene: isPreviewScene);

            float3 cullingCenterWS;
            float cullingRadius;
            float vsmEffectiveRadius;
            float3 cullShapeParams;
            float4 shadingShapeParams;
            float spotConeAxisScale = 1.0f;
            float vsmSourceRadius = safeShapeRadius;

            switch (kind)
            {
                case VividLocalLightKind.Spot:
                {
                    ComputeSpotParameters(
                        innerSpotAngleDegrees,
                        spotAngleDegrees,
                        out float cosOuter,
                        out float tanOuter,
                        out float cotanOuter,
                        out float angleScale,
                        out float angleOffset);
                    ComputeSpotCullingSphere(positionWS, forwardWS, safeRange, tanOuter, out cullingCenterWS, out cullingRadius);
                    vsmEffectiveRadius = safeRange;
                    cullShapeParams = new float3(cosOuter, tanOuter, cotanOuter);
                    shadingShapeParams = new float4(safeShapeRadius, safeShapeRadius * safeShapeRadius, angleScale, angleOffset);
                    spotConeAxisScale = cotanOuter;
                    break;
                }

                case VividLocalLightKind.Box:
                {
                    float halfW = 0.5f * width;
                    float halfH = 0.5f * height;
                    float halfZ = 0.5f * safeRange;
                    float3 extents = new float3(halfW, halfH, halfZ);
                    cullingCenterWS = positionWS + forwardWS * halfZ;
                    cullingRadius = math.length(extents);
                    vsmEffectiveRadius = cullingRadius;
                    cullShapeParams = extents;
                    shadingShapeParams = new float4(
                        width,
                        height,
                        2.0f / math.max(width, 0.001f),
                        2.0f / math.max(height, 0.001f));
                    break;
                }

                case VividLocalLightKind.Rect:
                {
                    float halfZ = 0.5f * safeRange;
                    cullingCenterWS = positionWS + forwardWS * halfZ;
                    float halfDiag = 0.5f * math.sqrt(width * width + height * height);
                    float diagonalRadius = safeRange + halfDiag;
                    cullingRadius = math.sqrt(diagonalRadius * diagonalRadius + halfZ * halfZ);
                    vsmEffectiveRadius = safeRange + halfDiag;
                    vsmSourceRadius = halfDiag;
                    float barnDoorRad = math.radians(math.clamp(barnDoorAngleDegrees, 0.0f, 90.0f));
                    cullShapeParams = new float3(0.5f * width, 0.5f * height, safeRange);
                    shadingShapeParams = new float4(width, height, math.cos(barnDoorRad), math.max(barnDoorLength, 0.0f));
                    break;
                }

                case VividLocalLightKind.Tube:
                {
                    float halfW = 0.5f * width;
                    float3 extents = new float3(halfW + safeRange, safeRange, safeRange);
                    cullingCenterWS = positionWS;
                    cullingRadius = math.length(extents);
                    vsmEffectiveRadius = safeRange + halfW;
                    vsmSourceRadius = halfW;
                    cullShapeParams = new float3(halfW, safeRange, safeRange);
                    shadingShapeParams = new float4(width, 0.0f, 0.0f, 0.0f);
                    break;
                }

                default: // Point
                {
                    cullingCenterWS = positionWS;
                    cullingRadius = safeRange;
                    vsmEffectiveRadius = safeRange;
                    cullShapeParams = new float3(safeRange, safeRange, safeRange);
                    shadingShapeParams = new float4(safeShapeRadius, safeShapeRadius * safeShapeRadius, 0.0f, 0.0f);
                    break;
                }
            }

            float basePower = math.max(linearColor.x, math.max(linearColor.y, linearColor.z));
            float power = kind switch
            {
                VividLocalLightKind.Rect => basePower * width * height,
                VividLocalLightKind.Tube => basePower * width,
                _ => basePower,
            };

            float invRangeSq = 1.0f / math.max(safeRange * safeRange, 1e-6f);

            cullGpuData = new VividLocalLightCullGpuData
            {
                positionWS = positionWS,
                range = safeRange,
                cullingCenterWS = cullingCenterWS,
                cullingRadius = cullingRadius,
                rotationWS = rotationWS,
                shapeParams = cullShapeParams,
                typeAndFlags = typeAndFlags,
            };

            shadingGpuData = new VividLocalLightShadingGpuData
            {
                positionWS = positionWS,
                range = safeRange,
                color = linearColor,
                typeAndFlags = typeAndFlags,
                directionWS = forwardWS,
                rangeAttenuationScale = invRangeSq,
                rightWS = rightWS,
                rangeAttenuationBias = 1.0f,
                upWS = upWS,
                shadowStrength = clampedShadowStrength,
                shapeParams = shadingShapeParams,
                volumetricDimmer = effVolDimmer,
                volumetricShadowDimmer = effVolShadowDimmer,
                volumetricFadeDistance = effVolFade,
                renderingLayerMask = renderingLayerMask,
                power = math.max(power, 0.0f),
                indirectMultiplier = math.max(indirectMultiplier, 0.0f),
                spotConeAxisScale = spotConeAxisScale,
                reserved = 0u,
            };

            cullRecord = new VividLocalLightCullRecord
            {
                cullingCenterWS = cullingCenterWS,
                cullingRadius = cullingRadius,
                positionWS = positionWS,
                vsmEffectiveRadius = vsmEffectiveRadius,
                stableSlotIndex = stableSlotIndex,
                sceneHandle = sceneHandle,
                cullingMask = cullingMask,
                flagsAndKind = typeAndFlags,
            };

            shadowMeta = new VividLocalLightShadowMeta
            {
                lightEntityId = lightEntityId,
                spotAngle = spotAngleDegrees,
                sourceRadius = vsmSourceRadius,
                shadowStrength = clampedShadowStrength,
                reserved = 0u,
            };
        }

        internal static void PackTransientLight(
            int stableSlotIndex,
            in VividTransientLocalLightDesc desc,
            out VividLocalLightCullGpuData cullGpuData,
            out VividLocalLightShadingGpuData shadingGpuData,
            out VividLocalLightCullRecord cullRecord)
        {
            ExtractBasisFromQuaternion(
                desc.RotationWS,
                out float3 rightWS,
                out float3 upWS,
                out float3 forwardWS,
                out float4 rotationWS);

            PackLocalLight(
                stableSlotIndex,
                lightEntityId: 0ul,
                desc.LightKind,
                desc.PositionWS,
                rightWS,
                upWS,
                forwardWS,
                rotationWS,
                desc.Range,
                math.max(desc.LinearColor, float3.zero),
                desc.SpotAngleDegrees,
                desc.InnerSpotAngleDegrees,
                desc.AreaSize,
                desc.ShapeRadius,
                barnDoorAngleDegrees: VividAdditionalLightData.DefaultBarnDoorAngle,
                barnDoorLength: VividAdditionalLightData.DefaultBarnDoorLength,
                shadowStrength: 0.0f,
                castShadows: false,
                affectVolumetric: desc.AffectVolumetric,
                volumetricDimmer: desc.VolumetricDimmer,
                volumetricShadowDimmer: 0.0f,
                volumetricFadeDistance: desc.VolumetricFadeDistance,
                renderingLayerMask: desc.RenderingLayerMask,
                indirectMultiplier: desc.IndirectMultiplier,
                sceneHandle: desc.SceneHandle,
                cullingMask: desc.CullingMask,
                isDynamicZone: true,
                isPreviewScene: false,
                out cullGpuData,
                out shadingGpuData,
                out cullRecord,
                out _);
        }

        /// <summary>
        /// Transform-only fast path: updates world position, orthonormal orientation, and tight culling center
        /// directly from an ObjectDispatcher GlobalTRS matrix without touching managed Light properties.
        /// </summary>
        internal static void UpdateTransformOnly(
            float4x4 localToWorld,
            ref VividLocalLightCullGpuData cullGpuData,
            ref VividLocalLightShadingGpuData shadingGpuData,
            ref VividLocalLightCullRecord cullRecord)
        {
            ExtractOrthonormalBasis(
                localToWorld,
                out float3 positionWS,
                out float3 rightWS,
                out float3 upWS,
                out float3 forwardWS,
                out float4 rotationWS);

            VividLocalLightKind kind = VividLocalLightFlagUtility.GetKind(cullGpuData.typeAndFlags);
            float safeRange = cullGpuData.range;
            float3 cullingCenterWS;
            float cullingRadius = cullGpuData.cullingRadius;

            switch (kind)
            {
                case VividLocalLightKind.Spot:
                {
                    float tanOuter = cullGpuData.shapeParams.y;
                    ComputeSpotCullingSphere(positionWS, forwardWS, safeRange, tanOuter, out cullingCenterWS, out cullingRadius);
                    break;
                }
                case VividLocalLightKind.Box:
                {
                    float halfZ = cullGpuData.shapeParams.z;
                    cullingCenterWS = positionWS + forwardWS * halfZ;
                    break;
                }
                case VividLocalLightKind.Rect:
                {
                    float halfZ = 0.5f * safeRange;
                    cullingCenterWS = positionWS + forwardWS * halfZ;
                    break;
                }
                default: // Point, Tube
                {
                    cullingCenterWS = positionWS;
                    break;
                }
            }

            cullGpuData.positionWS = positionWS;
            cullGpuData.cullingCenterWS = cullingCenterWS;
            cullGpuData.cullingRadius = cullingRadius;
            cullGpuData.rotationWS = rotationWS;

            shadingGpuData.positionWS = positionWS;
            shadingGpuData.directionWS = forwardWS;
            shadingGpuData.rightWS = rightWS;
            shadingGpuData.upWS = upWS;

            cullRecord.positionWS = positionWS;
            cullRecord.cullingCenterWS = cullingCenterWS;
            cullRecord.cullingRadius = cullingRadius;
        }

        internal static void ComputeSpotParameters(
            float innerSpotAngleDegrees,
            float outerSpotAngleDegrees,
            out float cosOuter,
            out float tanOuter,
            out float cotanOuter,
            out float angleScale,
            out float angleOffset)
        {
            float innerHalfDeg = math.clamp(innerSpotAngleDegrees * 0.5f, 0.0f, MaxHalfSpotDegrees);
            float minOuterHalfDeg = math.min(innerHalfDeg + MinAngleRange, MaxHalfSpotDegrees);
            float outerHalfDeg = math.clamp(outerSpotAngleDegrees * 0.5f, minOuterHalfDeg, MaxHalfSpotDegrees);

            float cosInner = math.cos(math.radians(innerHalfDeg));
            cosOuter = math.clamp(math.cos(math.radians(outerHalfDeg)), 0.0f, 0.999999f);
            float sinOuter = math.sqrt(math.max(1.0f - cosOuter * cosOuter, 1e-6f));
            tanOuter = cosOuter > 1e-6f ? sinOuter / cosOuter : 1e6f;
            cotanOuter = cosOuter / sinOuter;

            float angleRange = math.max(cosInner - cosOuter, MinAngleRange);
            angleScale = 1.0f / angleRange;
            angleOffset = -cosOuter * angleScale;
        }

        internal static void ComputeSpotCullingSphere(
            float3 positionWS,
            float3 forwardWS,
            float range,
            float tanOuter,
            out float3 cullingCenterWS,
            out float cullingRadius)
        {
            float centerDist;
            if (tanOuter <= 1.0f)
            {
                centerDist = 0.5f * range * (1.0f + tanOuter * tanOuter);
                cullingRadius = centerDist;
            }
            else
            {
                centerDist = range;
                cullingRadius = range * tanOuter;
            }

            cullingCenterWS = positionWS + forwardWS * centerDist;
        }

        internal static float3 NormalizeSafe(float3 v, float3 fallback)
        {
            float lenSq = math.lengthsq(v);
            return lenSq > 1e-8f ? v * math.rsqrt(lenSq) : fallback;
        }
    }
}
