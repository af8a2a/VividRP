#ifndef VIVIDRP_HEIGHT_FOG_COMMON_INCLUDED
#define VIVIDRP_HEIGHT_FOG_COMMON_INCLUDED

// Verbatim logic port of UE 5.7.4 HeightFogCommon.ush (SHA256: 00001EA7CF79C2B3)
// and VolumetricFog Z-slice parameterization (RenderUtils.h CalculateGridZParams).
//
// Deviation Log vs UE 5.7.4:
// - World unit is Unity meters (instead of UE centimeters):
//   - FogDensity & FogHeightFalloff are converted on CPU via * 0.1f (1/m), keeping UE artist ranges intact.
//   - NearOffset in CalculateGridZParams is 0.095 m (UE: 0.095 * 100 cm).
// - World vertical axis is Unity +Y (UE uses +Z); horizontal EndDistance projects onto XZ (UE uses XY);
//   InscatteringColorCubemap rotates around world Y (UE rotates around Z).
// - DistantSkyLightLUT is read from _VividDistantSkyLightLutBuffer[0].rgb (bound by VividSkyAtmosphereSystem).

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Environment/VividParticipatingMediaCommon.hlsl"

#define VIVID_FOG_FLT_EPSILON  0.001f
#define VIVID_FOG_FLT_EPSILON2 0.01f
#define VIVID_LFV_MAX_INSTANCES_PER_TILE 32u

CBUFFER_START(VividFogCB)
    float4 _FogExponentialParams;              // x=OriginTerm0, y=Falloff0 (1/m), z=MaxObserverHeightY, w=StartDistMeters
    float4 _FogExponentialParams2;             // x=OriginTerm1, y=Falloff1 (1/m), z=Density1 (1/m), w=Height1Meters
    float4 _FogExponentialParams3;             // x=Density0 (1/m), y=Height0Meters, z=UseCubemap (0/1), w=CutoffDistMeters
    float4 _FogColorParameter;                 // xyz=FogInscatteringLuminance, w=MinFogOpacity (1 - FogMaxOpacity)
    float4 _FogSkyAtmosAmbientScale;           // xyz=SkyAtmosAmbientColorScale, w=SkyAtmosHeightFogContribution
    float4 _FogDirectionalInscatteringDir;     // xyz=MainLightDirWS (to sun), w=DirInscatteringStartDist (<0 disables)
    float4 _FogDirectionalInscatteringColor;   // xyz=DirInscatteringLuminance, w=DirInscatteringExponent
    float4 _FogInscatteringTexParams;          // x=MipDistScale, y=MipDistBias, z=CubemapMaxMip, w=EndDistMeters
    float4 _FogCubemapRotAndFlags;             // x=sin(rot), y=cos(rot), z=MatchVolumetricFog (0/1), w=HasActiveSkyAtmos (0/1)
    float4 _FogAtmosLight0OnGround;            // xyz=Light0GroundPostTransmittance, w=Enabled (0/1)
    float4 _FogAtmosLight1OnGround;            // xyz=Light1GroundPostTransmittance, w=Enabled (0/1)
    float4 _FogAtmosLight1Dir;                 // xyz=Light1DirWS, w=OverrideLightColorsWithHeightFog (0/1)

    float4 _VolFogGridSize;                    // xyz=ViewGridSize, w=GridPixelSize
    float4 _VolFogInvGridSize;                 // xyz=1/ViewGridSize, w=MaxDistanceMeters
    float4 _VolFogGridZParams;                 // x=B, y=O, z=S, w=ApplyVolumetricFog (0/1)
    float4 _VolFogStartAndFade;                // x=StartDistMeters, y=NearFadeInDistInv, z=UpsampleJitterMult, w=HistoryWeight
    float4 _VolFogAlbedoAndPhaseG;             // xyz=VolumetricFogAlbedo, w=VolumetricFogPhaseG
    float4 _VolFogEmissiveAndExtScale;         // xyz=VolumetricFogEmissive, w=VolumetricFogExtinctionScale
    float4 _VolFogScreenToVolumeUV;            // xy=SVPosToVolumeUV, zw=UVMax
    float4 _VolFogSkyLightParams;              // xyz=SkyLightTint*Intensity, w=SkyLightVolumetricScatteringIntensity
    float4 _VolFogHistoryParams;               // x=HistoryValid (0/1), y=PrevPreExposureInv, z=FrameIndexMod8, w=UseGlobalSdfSkyOcclusion (0/1)
    float4 _VolFogShadowAndMisc;               // x=UseDirectionalShadowing (0/1), y=StaticLightingScatteringIntensity, z=GlobalSdfMaxOccDistMeters, w=HistoryMissSupersampleCount
    float4 _VolFogViewportSize;                // xy=ViewportSize, zw=InvViewportSize

    float4 _LfvTileParams;                     // x=TileResX, y=TileResY, z=TilePixelSize, w=InstanceCount
    float4 _LfvBehaviorParams;                 // x=MaxDensityIntoVolFog, y=RenderInVolFog (0/1), z=GlobalStartDistMeters, w=UseHzbCulling (0/1)
    float4 _LfvDirLightColor;                  // xyz=DirLightColorForLFV, w=HzbMipCount
    float4 _LfvDirLightDir;                    // xyz=DirLightDirWS, w=CameraNearPlaneMeters

    float4 _FogCameraPositionWS;               // xyz=CameraPositionWS, w=0
    float4 _FogCameraForwardWS;                // xyz=CameraForwardWS, w=0

    float4x4 _FogUnjitteredClipToRelWorld;
    float4x4 _FogUnjitteredRelWorldToClip;
    float4x4 _FogUnjitteredPrevRelWorldToClip;

    float4 _VolFogJitterOffsets[8];
CBUFFER_END

// -----------------------------------------------------------------------------
// Volumetric Fog Z-slice parameterization (UE RenderUtils.h / HeightFogCommon.ush)
// -----------------------------------------------------------------------------

float VividComputeNormalizedZSliceFromDepth(float sceneDepthMeters)
{
    float arg = max(sceneDepthMeters * _VolFogGridZParams.x + _VolFogGridZParams.y, 1e-6f);
    return log2(arg) * _VolFogGridZParams.z * _VolFogInvGridSize.z;
}

float VividComputeDepthFromZSlice(float zSlice)
{
    float safeB = max(abs(_VolFogGridZParams.x), 1e-8f) * (_VolFogGridZParams.x >= 0.0f ? 1.0f : -1.0f);
    float safeS = max(_VolFogGridZParams.z, 1e-4f);
    return (exp2(zSlice / safeS) - _VolFogGridZParams.y) / safeB;
}

// Reconstructs camera-relative world position (meters) for a VolumetricFog froxel cell.
// Maps grid cells directly to screen pixels via GridPixelSize so non-multiple resolutions (e.g. 1080p / 16 = 67.5)
// stay pixel-exact with SVPos * _VolFogScreenToVolumeUV.
float3 VividComputeCellRelWorldPosition(uint3 gridCoord, float3 cellOffset, out float sceneDepthMeters)
{
    float2 screenUV = (float2(gridCoord.xy) + cellOffset.xy) * _VolFogGridSize.w * _VolFogViewportSize.zw;
    float2 ndcXY = screenUV * 2.0f - 1.0f;
#if UNITY_UV_STARTS_AT_TOP
    ndcXY.y = -ndcXY.y;
#endif

    sceneDepthMeters = max(VividComputeDepthFromZSlice(max((float)gridCoord.z + cellOffset.z, 0.0f)), _LfvDirLightDir.w);

    // Build ray from camera through (ndcXY, farPlane) and scale so dot(ray, camForward) == sceneDepthMeters.
    float4 farClip = float4(ndcXY, UNITY_RAW_FAR_CLIP_VALUE, 1.0f);
    float4 farRelWS = mul(_FogUnjitteredClipToRelWorld, farClip);
    float3 rayDir = farRelWS.xyz / max(abs(farRelWS.w), 1e-6f);
    float projForward = max(dot(rayDir, _FogCameraForwardWS.xyz), 1e-5f);
    return rayDir * (sceneDepthMeters / projForward);
}

float3 VividComputeCellRelWorldPosition(uint3 gridCoord, float3 cellOffset)
{
    float unusedDepth;
    return VividComputeCellRelWorldPosition(gridCoord, cellOffset, unusedDepth);
}

float3 VividComputeHistoryVolumeUVFromRelWorld(float3 relWorldPos, out float prevSceneDepthMeters)
{
    float4 clipPos = mul(_FogUnjitteredPrevRelWorldToClip, float4(relWorldPos, 1.0f));
    prevSceneDepthMeters = clipPos.w;
    if (clipPos.w <= 1e-5f)
        return float3(-1.0f, -1.0f, -1.0f);

    float2 ndcXY = clipPos.xy / clipPos.w;
#if UNITY_UV_STARTS_AT_TOP
    ndcXY.y = -ndcXY.y;
#endif
    float2 screenUV = ndcXY * 0.5f + 0.5f;
    float2 volumeUV = screenUV * _VolFogViewportSize.xy * _VolFogScreenToVolumeUV.xy;
    float zSlice = VividComputeNormalizedZSliceFromDepth(clipPos.w);
    return float3(volumeUV, zSlice);
}

// -----------------------------------------------------------------------------
// Exponential Height Fog (UE 5.7.4 HeightFogCommon.ush:140-470)
// -----------------------------------------------------------------------------

float3 VividComputeHeightFogInscatteringColor(
    float3 cameraToReceiver,
    float cameraToReceiverLength,
    TextureCube fogInscatteringCubemap,
    SamplerState fogInscatteringSampler,
    float3 distantSkyLightColor)
{
    float3 inscattering = _FogColorParameter.xyz;

    if (_FogExponentialParams3.z > 0.5f)
    {
        float fadeAlpha = saturate(cameraToReceiverLength * _FogInscatteringTexParams.x + _FogInscatteringTexParams.y);
        float3 lookupVec = cameraToReceiver;
        // Rotate around Unity world Y axis (UE rotates around Z).
        float sinRot = _FogCubemapRotAndFlags.x;
        float cosRot = _FogCubemapRotAndFlags.y;
        lookupVec.xz = float2(
            dot(lookupVec.xz, float2(cosRot, -sinRot)),
            dot(lookupVec.xz, float2(sinRot,  cosRot)));

        float3 dirColor = fogInscatteringCubemap.SampleLevel(fogInscatteringSampler, lookupVec, 0.0f).rgb;
        float3 nonDirColor = fogInscatteringCubemap.SampleLevel(fogInscatteringSampler, lookupVec, _FogInscatteringTexParams.z).rgb;
        inscattering *= lerp(nonDirColor, dirColor, fadeAlpha);
    }

    if (_FogCubemapRotAndFlags.w > 0.5f)
    {
        float3 skyAmbient = _FogSkyAtmosAmbientScale.rgb * _FogSkyAtmosAmbientScale.www * distantSkyLightColor;
        if (_FogCubemapRotAndFlags.z > 0.5f)
        {
            skyAmbient *= _VolFogAlbedoAndPhaseG.rgb;
        }
        inscattering += skyAmbient;
    }

    return inscattering;
}

// Line integral of d(y) = Density * exp2(-Falloff * y) along ray segment.
// Verbatim from UE 5.7.4 HeightFogCommon.ush:192-199.
float VividCalculateLineIntegralShared(float fogHeightFalloff, float rayDirectionY, float rayOriginTerms)
{
    float falloff = max(-127.0f, fogHeightFalloff * rayDirectionY);
    float lineIntegral = (1.0f - exp2(-falloff)) / falloff;
    float lineIntegralTaylor = log(2.0f) - (0.5f * log(2.0f) * log(2.0f)) * falloff;
    return rayOriginTerms * (abs(falloff) > VIVID_FOG_FLT_EPSILON2 ? lineIntegral : lineIntegralTaylor);
}

// Evaluates analytical dual-layer Exponential Height Fog.
// Returns float4(UnexposedInscatteringRGB, Transmittance).
float4 VividGetExponentialHeightFog(
    float3 worldPositionRelativeToCamera,
    float excludeDistance,
    TextureCube fogInscatteringCubemap,
    SamplerState fogInscatteringSampler,
    float3 distantSkyLightColor)
{
    float3 worldCameraOrigin = _FogCameraPositionWS.xyz;
    float3 cameraToReceiver = worldPositionRelativeToCamera;

    const float minFogOpacity = _FogColorParameter.w;
    const float maxWorldObserverHeight = _FogExponentialParams.z;
    const float3 worldObserverOrigin = float3(
        worldCameraOrigin.x,
        min(worldCameraOrigin.y, maxWorldObserverHeight),
        worldCameraOrigin.z);

    // Apply horizontal end fog distance projected on the Unity XZ plane.
    const float endDistance = _FogInscatteringTexParams.w;
    const float lenXZSqr = dot(cameraToReceiver.xz, cameraToReceiver.xz);
    if (endDistance > 0.0f && lenXZSqr > (endDistance * endDistance))
    {
        cameraToReceiver *= endDistance / sqrt(max(1.0f, lenXZSqr));
    }

    cameraToReceiver.y += worldCameraOrigin.y - worldObserverOrigin.y;
    float lenSqr = dot(cameraToReceiver, cameraToReceiver);
    float lenInv = rsqrt(max(lenSqr, 1e-8f));
    float cameraToReceiverLength = lenSqr * lenInv;
    float3 cameraToReceiverNormalized = cameraToReceiver * lenInv;

    float rayOriginTerms = _FogExponentialParams.x;
    float rayOriginTermsSecond = _FogExponentialParams2.x;
    float rayLength = cameraToReceiverLength;
    float rayDirectionY = cameraToReceiver.y;

    // Factor in StartDistance / VolumetricFog exclusion distance.
    excludeDistance = max(excludeDistance, _FogExponentialParams.w);
    if (excludeDistance > 0.0f)
    {
        if (excludeDistance >= cameraToReceiverLength)
            return float4(0.0f, 0.0f, 0.0f, 1.0f);

        float excludeIntersectionTime = excludeDistance * lenInv;
        float cameraToExclusionY = excludeIntersectionTime * cameraToReceiver.y;
        float exclusionIntersectionY = worldObserverOrigin.y + cameraToExclusionY;
        float exclusionToReceiverY = cameraToReceiver.y - cameraToExclusionY;

        rayLength = (1.0f - excludeIntersectionTime) * cameraToReceiverLength;
        rayDirectionY = exclusionToReceiverY;

        float exponent0 = max(-127.0f, _FogExponentialParams.y * (exclusionIntersectionY - _FogExponentialParams3.y));
        rayOriginTerms = _FogExponentialParams3.x * exp2(-exponent0);

        float exponent1 = max(-127.0f, _FogExponentialParams2.y * (exclusionIntersectionY - _FogExponentialParams2.w));
        rayOriginTermsSecond = _FogExponentialParams2.z * exp2(-exponent1);
    }

    float lineIntegralShared = VividCalculateLineIntegralShared(_FogExponentialParams.y, rayDirectionY, rayOriginTerms);
    if (_FogExponentialParams2.z > 0.0f)
    {
        lineIntegralShared += VividCalculateLineIntegralShared(_FogExponentialParams2.y, rayDirectionY, rayOriginTermsSecond);
    }

    float exponentialHeightLineIntegral = lineIntegralShared * rayLength;

    float3 inscatteringColor = VividComputeHeightFogInscatteringColor(
        cameraToReceiver,
        cameraToReceiverLength,
        fogInscatteringCubemap,
        fogInscatteringSampler,
        distantSkyLightColor);

    float3 directionalInscattering = 0.0f;
    const bool matchVFog = _FogCubemapRotAndFlags.z > 0.5f;
    const bool hasSkyAtmos = _FogCubemapRotAndFlags.w > 0.5f;

    if (_FogDirectionalInscatteringDir.w >= 0.0f && _FogExponentialParams3.z <= 0.5f)
    {
        const float uniformPhase = 1.0f / (4.0f * PI);
        float3 dirLightInscattering = 0.0f;

        if (hasSkyAtmos)
        {
            if (_FogAtmosLight0OnGround.w > 0.5f)
            {
                float3 dirColor0 = _FogDirectionalInscatteringColor.xyz
                    + _FogSkyAtmosAmbientScale.w * _FogAtmosLight0OnGround.rgb;
                float phase0 = matchVFog
                    ? VividHenyeyGreensteinPhase(_VolFogAlbedoAndPhaseG.w, dot(-cameraToReceiverNormalized, _FogDirectionalInscatteringDir.xyz))
                    : pow(saturate(dot(cameraToReceiverNormalized, _FogDirectionalInscatteringDir.xyz)), _FogDirectionalInscatteringColor.w) * uniformPhase;
                dirLightInscattering += dirColor0 * phase0;
            }

            if (_FogAtmosLight1OnGround.w > 0.5f)
            {
                float3 dirColor1 = _FogDirectionalInscatteringColor.xyz
                    + _FogSkyAtmosAmbientScale.w * _FogAtmosLight1OnGround.rgb;
                float phase1 = matchVFog
                    ? VividHenyeyGreensteinPhase(_VolFogAlbedoAndPhaseG.w, dot(-cameraToReceiverNormalized, _FogAtmosLight1Dir.xyz))
                    : pow(saturate(dot(cameraToReceiverNormalized, _FogAtmosLight1Dir.xyz)), _FogDirectionalInscatteringColor.w) * uniformPhase;
                dirLightInscattering += dirColor1 * phase1;
            }
        }
        else
        {
            float phase0 = matchVFog
                ? VividHenyeyGreensteinPhase(_VolFogAlbedoAndPhaseG.w, dot(-cameraToReceiverNormalized, _FogDirectionalInscatteringDir.xyz))
                : pow(saturate(dot(cameraToReceiverNormalized, _FogDirectionalInscatteringDir.xyz)), _FogDirectionalInscatteringColor.w);
            dirLightInscattering = _FogDirectionalInscatteringColor.xyz * phase0;
        }

        float dirStartDist = matchVFog ? 0.0f : _FogDirectionalInscatteringDir.w;
        float dirLineIntegral = lineIntegralShared * max(rayLength - dirStartDist, 0.0f);
        float dirFogFactor = saturate(exp2(-dirLineIntegral));
        directionalInscattering = dirLightInscattering * (1.0f - dirFogFactor);
    }

    if (matchVFog)
    {
        directionalInscattering *= _VolFogAlbedoAndPhaseG.rgb;
    }

    float expFogFactor = max(saturate(exp2(-exponentialHeightLineIntegral)), minFogOpacity);

    if (_FogExponentialParams3.w > 0.0f && cameraToReceiverLength > _FogExponentialParams3.w)
    {
        expFogFactor = 1.0f;
        directionalInscattering = 0.0f;
    }

    float3 fogColor = inscatteringColor * (1.0f - expFogFactor) + directionalInscattering;
    return float4(fogColor, expFogFactor);
}

// Excludes the VolumetricFog near-field along ViewZ when VolumetricFog is active,
// providing seamless analytical HeightFog handoff beyond VolumetricFogViewDistanceMeters.
float4 VividCalculateHeightFog(
    float3 worldPositionRelativeToCamera,
    TextureCube fogInscatteringCubemap,
    SamplerState fogInscatteringSampler,
    float3 distantSkyLightColor)
{
    float excludeDistance = 0.0f;
    if (_VolFogGridZParams.w > 0.5f && _VolFogInvGridSize.w > 0.0f)
    {
        float lenSqr = dot(worldPositionRelativeToCamera, worldPositionRelativeToCamera);
        float3 viewDir = worldPositionRelativeToCamera * rsqrt(max(lenSqr, 1e-8f));
        float cosAngle = dot(viewDir, _FogCameraForwardWS.xyz);
        float invCosAngle = cosAngle > VIVID_FOG_FLT_EPSILON ? rcp(cosAngle) : 0.0f;
        excludeDistance = _VolFogInvGridSize.w * invCosAngle;
    }

    return VividGetExponentialHeightFog(
        worldPositionRelativeToCamera,
        excludeDistance,
        fogInscatteringCubemap,
        fogInscatteringSampler,
        distantSkyLightColor);
}

// Combines pre-exposed 3D VolumetricFog integrated volume with un-exposed analytical far-field fog.
// Returns float4(UnexposedCombinedInscatteringRGB, CombinedTransmittance).
float4 VividCombineVolumetricFog(
    float4 globalFogUnexposed,
    float3 volumeUV,
    float sceneDepthMeters,
    Texture3D<float4> integratedLightScatteringTex,
    SamplerState linearClampSampler,
    float oneOverPreExposure)
{
    float4 volLookup = float4(0.0f, 0.0f, 0.0f, 1.0f);
    if (_VolFogGridZParams.w > 0.5f)
    {
        volLookup = integratedLightScatteringTex.SampleLevel(linearClampSampler, volumeUV, 0.0f);
        // IntegratedLightScattering stores pre-exposed luminance; remove pre-exposure so caller applies it uniformly.
        volLookup.rgb *= oneOverPreExposure;

        float startMask = saturate((sceneDepthMeters - _VolFogStartAndFade.x) * 100000000.0f);
        volLookup = lerp(float4(0.0f, 0.0f, 0.0f, 1.0f), volLookup, startMask);
    }

    return float4(volLookup.rgb + globalFogUnexposed.rgb * volLookup.a, volLookup.a * globalFogUnexposed.a);
}

#endif // VIVIDRP_HEIGHT_FOG_COMMON_INCLUDED
